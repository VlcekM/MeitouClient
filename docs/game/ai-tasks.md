# AI task tables

Task names/IDs: `src/Meitou.Data/Gameplay/Ai/TaskType.cs` (all 288 named rows checked against this research). IDs 289/290 are unnamed in FCS. See [AI](ai.md) for runtime semantics; lock, door, cage and lockpicking task behaviour (76-80, 107, 110, 133, 140, 155, 162, 166/167, 185/186, 195-201, 207, 285/286) is in [locks](locks.md). Tables retain factory mappings and all TaskData/state values; repeated enum names and condition names are represented by IDs.

## taskType to Task class

**Verified** (the Tasker factory `FUN_14032ebd0` switches on a byte table at `140330408` indexed by taskType - 1; the table was read
from the exe bytes with a probe, each case body was matched to the RTTI `Task_*` class its constructor installs, and the resulting
type-to-class list agrees for all 290 rows, including 147 default cases). 290 jump-table entries versus
289 names in `fcs_enums.def`: types 289 and 290 build `Task_Follow` and `Task_BashDoor` and have no enum name.
147 types fall through to `Task_Blank` (the factory's default case): no behaviour of their own from this factory.
The per-type record census is omitted; it can be regenerated from merged AI_TASK data.

Factory mappings grouped by identical class; each ID occurs exactly once:

- (goal; Task_Blank; 45 Bodyguard has no act of its own, a contract's following is goal 44's; Meitou weighs 45 as a fight goal): 8, 9, 10, 11, 13, 14, 15, 16, 17, 18, 19, 20, 21, 23, 24, 30, 32, 33, 34, 37, 38, 39, 41, 42, 43, 45, 46, 47, 48, 49, 50, 54, 55, 56, 57, 58, 59, 63, 66, 70, 84, 85, 86, 88, 89, 90, 91, 94, 101, 104, 105, 106, 109, 111, 112, 113, 114, 115, 117, 118, 120, 122, 125, 126, 131, 132, 135, 137, 138, 139, 142, 143, 144, 145, 148, 149, 151, 152, 153, 154, 155, 157, 158, 160, 167, 168, 169, 172, 173, 177, 178, 179, 183, 184, 187, 188, 189, 190, 191, 192, 193, 194, 195, 197, 202, 203, 204, 205, 206, 211, 212, 214, 217, 218, 222, 223, 230, 232, 233, 234, 237, 238, 239, 242, 243, 245, 248, 250, 251, 252, 254, 255, 259, 260, 265, 268, 270, 271, 273, 275, 276, 277, 279, 281, 282, 283, 288
- Task_AddMaterialsToBuilding: 71
- Task_BashDoor: 81, 123, 226, 272, 287, 290
- Task_BruteForceLock: 286
- Task_BruteForceShackles: 186
- Task_Build: 2, 95
- Task_CloseDoor: 73, 75
- Task_Crouch: 27
- Task_CuffTarget: 166
- Task_CutLock: 285
- Task_CutShackles: 185
- Task_Dismantle: 96
- Task_DogLimbRunningPlay: 278
- Task_EatingCrops: 231
- Task_EatPrisoner: 220
- Task_EmptyMachine: 284
- Task_EmptyMachine / Task_Pickup: 92
- Task_EmptyMachine_BuildMats / Task_Pickup: 247
- Task_EnterBuilding: 156
- Task_EquipBestWeapon: 6, 264
- Task_FeedCorpseIntoMachine: 136
- Task_FillMachine: 93, 124
- Task_FirstAid: 25, 60, 269
- Task_FirstAidRig: 249
- Task_FocusedMeleeAttack: 5, 61
- Task_Follow: 31, 44, 253, 289
- Task_FollowAndTalk: 164 (built on the Task_Follow constructor, then its vtable installed)
- Task_FollowLeader: 141, 171
- Task_GetOutOfBed: 116, 208, 257
- Task_GetOutOfCage: 133, 207, 256
- Task_GetSlave: 174
- Task_GetUp: 52, 65
- Task_GoHomeTown: 128
- Task_GoHomeTownFast: 127
- Task_grabOneFood: 244
- Task_HuntingSmell: 176
- Task_InvestigateAlarms: 209, 210
- Task_Kidnapping: 246
- Task_KillPrisoner: 134, 196
- Task_LeaveBuilding: 200
- Task_LiftSomething: 68, 170, 213, 225, 240
- Task_LockDoor: 77, 79, 162, 198
- Task_Loot_AI / Task_Pickup: 3 (Task_Loot_AI for a character target, hand type 1)
- Task_Loot_Order: 26
- Task_Loot_ResourcesWeHaveStorageFor: 241
- Task_MakeAnnouncement: 103, 129
- Task_MakeTargetStandStill: 64
- Task_ManTheGate: 180
- Task_MeleeAttack: 4, 227
- Task_Move: 1, 29, 40, 67
- Task_MoveBowRange: 267
- Task_MoveToDoor: 82
- Task_MoveToDoor_CurrentLocation: 83
- Task_MoveToDoor_Gate_ChooseSide: 121
- Task_MoveToDoor_Inside: 163
- Task_MoveToDoor_Outside: 199
- Task_OpenDoor: 72, 74
- Task_OperateMachine: 87, 221
- Task_OperateMachine / Task_UseTurret: 146, 235
- Task_Patrol: 22
- Task_PatrolTown: 36
- Task_PatrolTownViolent: 216
- Task_PickLock: 76
- Task_PickLock_Shackles: 201
- Task_PlayerTalkto: 12
- Task_ProcessNewSlave: 182
- Task_Prospecting: 150
- Task_PutDownObject: 69
- Task_PutInSomething: 99, 108
- Task_RangedAttack: 262, 263, 266
- Task_ReleasePrisoner: 110
- Task_Runaway: 35, 280
- Task_SheatheWeapon: 7
- Task_Shopping: 119
- Task_SleepOnFloor: 175, 261
- Task_StandAtNode: 51
- Task_StandStill: 62
- Task_StealthKO: 228, 229
- Task_StripWeapons: 181
- Task_Stumble: 147
- Task_TakeIntruderOutside: 224
- Task_TakeIntruderOutsideTown: 274
- Task_TakeOffCuffs: 219
- Task_TalktoPlayer: 102, 159, 161
- Task_TownStalker: 165
- Task_TravelToMissionTarget_ArmyFormation: 215
- Task_TravelToTargetTown: 53, 130
- Task_UnCrouch: 28
- Task_UnlockDoor: 78, 80, 140
- Task_UseBed: 98, 100, 258
- Task_UseCage: 107
- Task_UseTrainingDummy: 97
- Task_WorshipTarget: 236

## Build tasks

**Verified** (factory `FUN_14032ebd0`, order labels `FUN_14079b2d0`): player orders 2 "Build", 95 "Repair" (both
`Task_Build`), 96 "Dismantle" (`Task_Dismantle`); 71 `Task_AddMaterialsToBuilding`; 247 `Task_EmptyMachine_BuildMats`.
Conditions: 50 `hasBuildingMaterials` (`FUN_14059ba50`: nothing outstanding, or the character or its backpack holds
one of an outstanding item), 51 `buildingHasBuildingMaterials` (`FUN_1405a39c0`: site not stalled), 150
`HAVE_SOME_BUILD_MATS` (`FUN_140597530`, **Observed**: inventory holds the target's item). `Task_Build`
(`FUN_14034a440`) plays `medic` (sounds `Character_Build_Loop_Start/Stop`), pushes build work each update and ends
when the building is gone, the site stalls (back to the planner) or it completes. Work, delivery, fetching (115 -> 247),
the Engineer job (125), repair and dismantle: [buildings-production](buildings-production.md#construction-tick).
Meitou: rows 2 and 95 both need state 38 `hasOneWorkingArm` (**Observed**: the table, no provider row), so a build or repair order and the Engineer job (125, effect 2) skip a character with no working arm (`ConstructionSystem.HasWorkingArm`); Dismantle (row 96) is not checked.

## Prospecting

**Verified** (`Task_Prospecting` vtable `1416bf310`: init `140351c90`, update `140002f04`'s target; the HUD button `FUN_140721800`). Order 150, flags 0x41, condition `!me swim`. It is a `ProgressBarTask` (bar caption "Prospecting"). Each update: plays the `medic`
animation at speed 1, sets the character's state field (`+0x198`) to 4, adds the character's update time (`Character+0xc4`, [game-loop](game-loop.md#the-character-update-budget)) to the progress; at 1.0 it ends the task
(`FUN_1400522c0`) and hands the character's position, its science stat and its name to the Prospecting window ([ui-screens](ui-screens.md#prospecting)). There is no walking, no XP and no target: it runs where the character stands.

## TaskData registry

**Verified** (disassembly of the table builder `FUN_140319a60`, each registration call `FUN_14060ea00(type, memberFn, ...)` parsed,
then every row re-parsed from the decompile of the same function: 253 registration calls with 253 distinct type numbers, and type,
text, flag bits and the contents and order of lists A and B agree for all 253 rows; the decompile drops some trailing call arguments,
so the `!` on an effect and the `*` marker rest on the disassembly alone and are **Observed**). 251 of the 288 named types plus the
two unnamed types 289 and 290 are registered; 37 named types are not: 9, 10, 11, 18, 23, 27, 33, 46, 48, 49, 50, 54, 56, 63, 66, 70, 109, 111, 117,
120, 126, 145, 151, 154, 160, 178, 179, 191, 193, 205, 206, 229, 251, 252, 265, 267, 271.
Columns: display text (field +0x138), registration flag bits, condition list A (TaskData +0x4c; names prefixed `!` are required
false; `*` marks an entry whose second flag byte (+5) is set; the tests of lists A and B do not read it: their evaluator, AI vfunc 0 `FUN_14060f380`,
compares the state's answer with byte +4 alone, **Verified**, and no instruction of the AI code loads the byte, **Observed**, a search of the disassembly),
condition list B (+0xa8, at most 11) and the
single effect (+0x128). **List A is what a row achieves, list B what it needs, the effect the state a goal row wants another row
to achieve** (**Observed**, [planner](#planner)). The `ALWAYS_IMPOSSIBLE_TASK` row's text is the string "null". Two states (33 and 85)
are registered with an empty name.

A/B/effect use StateType IDs below; `isAtLocation` is two ids, 1 and 46 (67 Running achieves 46, so it is no provider of 1). `!` and `*` retain their original meanings; literal `none`/`-` remain unchanged. Unmapped or ambiguous names remain literal. Row order is registration order.

| ID | Text | Flags | A | B | Effect |
| ---: | --- | --- | --- | --- | --- |
| 1 | Moving | 0x63 | isAtLocation, !69, 40, 41 | 27, !24, !83, 60, 90, 59 | - |
| 29 | Move order | 0x63 | isAtLocation | !24, !83, 60, 90, 59 | - |
| 67 | Running | 0x63 | isAtLocation, 40, 41 | 27, !24, !83, 60, 90, 59 | - |
| 82 | Moving to door | 0x61 | 57 | 27, !24, !83, 90, 60 | - |
| 163 | Moving to door inside | 0x41 | 111 | 27, !24, !83, 90, 60 | - |
| 83 | Moving to current door | 0x41 | 58 | 27, !24, !83 | - |
| 199 | Moving to door outside | 0x41 | 126 | 27, !24, !83, 90, 60 | - |
| 104 | null | 0x77 | - | 20 | - |
| 180 | Gate guard | 0x1 | - | 91, 52 | - |
| 121 | Moving to gate | 0x61 | 91 | 27, !26, 60 | - |
| 122 | Open gate | 0x61 | 90 | !54 | 52 |
| 123 | Bashing gate | 0x21 | !54, 56 | !70, !iAmBeingMeleeAttacked immediate, 165, hasWeaponEquipped, 91, !52 | - |
| 290 | Bashing gate | 0x21 | !54, 56 | !70, !iAmBeingMeleeAttacked immediate, 165, hasWeaponEquipped, 91, !52 | - |
| 272 | Smashing | 0x21 | 163 | !70, 165, !iAmBeingMeleeAttacked immediate, hasWeaponEquipped, isAtLocation | - |
| 270 | Assaulting town | 0x21 | 90 | - | 163 |
| 189 | Worker | 0x1 | - | - | 123 |
| 190 | Worker | 0x1 | - | - | 136 |
| 87 | Operating machine | 0x1 | 123 | 38, 73, 2, !hasWeaponEquipped, !63, !62, !89, !169, 93, isAtLocation | - |
| 221 | Operating machine | 0x1 | 136 | 38, 73, 2, 93, !hasWeaponEquipped, isAtLocation | - |
| 152 | Operating automatic machine | 0x1 | - | 2, !hasWeaponEquipped | !62 |
| 124 | Hauling to | 0x1 | - | 2, 67, isAtLocation | - |
| 114 | Ditching to make space | 0x1 | 82 | - | !62 |
| 242 | Ditching resources | 0x1 | 147 | - | !62 |
| 184 | Ditching loot | 0x1 | !121 | - | !62 |
| 92 | Collecting resource | 0x1 | 66, !63, !169 | 82, isAtLocation | - |
| 247 | Collecting resource | 0x1 | 150 | 82, isAtLocation | - |
| 284 | Looting | 0x1 | 68 | 82, isAtLocation | - |
| 115 | Finding building mats | 0x1 | 50 | - | 150 |
| 93 | Filling machine | 0x1 | !62, 63* | 2, 67, !169, isAtLocation | - |
| 94 | Try filling machine | 0x1 | 67 | - | 66 |
| 113 | Try emptying machine | 0x1 | !63, 105, !66, !89 | - | !62 |
| 91 | Unjamming machine | 0x1 | !64 | !62, !63 | - |
| 90 | Unjam all machines | 0x1 | !65 | - | !64 |
| 89 | Keeping everything running | 0x1 | - | !65 | - |
| 88 | Delivering | 0x1 | - | isAtLocation | - |
| 84 | Open current door | 0x41 | 60 | - | 53 |
| 74 | Opening door here | 0x41 | 53 | !55, 58 | - |
| 75 | Closing door here | 0x41 | !53 | 58 | - |
| 85 | Open destination door | 0x41 | 59 | - | 52 |
| 72 | Opening door | 0x41 | 52 | !54, 57 | - |
| 73 | Closing door | 0x41 | !52 | !56, 57 | - |
| 77 | Locking door | 0x41 | 54 | !52, 70, !56, 57 | - |
| 78 | Unlocking door | 0x45 | !54 | 70, 57 | - |
| 140 | Unlocking door | 0x1 | !54 | 70, 57 | - |
| 79 | Locking door here | 0x41 | 55 | !52, 70, 58 | - |
| 162 | Locking door from inside | 0x41 | 112 | 70, 111, !52 | - |
| 198 | Locking door from outside | 0x41 | 127 | 70, 126, !52 | - |
| 80 | Unlocking door here | 0x41 | !55 | 70, 58 | - |
| 287 | Bashing door | 0x21 | !55, 56, 52 | !70, !128, hasWeaponEquipped, 57 | - |
| 195 | Locking up cages | 0x1 | - | - | 54 |
| 155 | Locking up | 0x1 | 87 | !strangers in house, 107 | 112 |
| 197 | Locking up from outside | 0x1 | - | !strangers in house, !107 | 127 |
| 86 | Opening up | 0x1 | !87 | - | 52 |
| 156 | Entering building | 0x61 | 107 | 90, 59 | - |
| 216 | Ransacking town | 0x1 | - | hasWeaponEquipped | 107 |
| 200 | Leaving building | 0x61 | !107 | 59 | - |
| 76 | Lockpicking | 0x55 | !54 | 38, 166, isAtLocation, !hasWeaponEquipped | - |
| 201 | Lockpicking Shackles | 0x55 | !114 | 38, 167, isAtLocation, !hasWeaponEquipped | - |
| 219 | Removing Shackles | 0x45 | !134 | !114 | - |
| 202 | Escaping | 0x55 | none | !134, !79 | - |
| 185 | Cutting shackles | 0x55 | !114 | 38, 122, isAtLocation, !hasWeaponEquipped | - |
| 285 | Cutting lock | 0x55 | !54 | 38, 122, isAtLocation, !hasWeaponEquipped | - |
| 186 | Breaking shackles | 0x55 | !114 | 38, isAtLocation | - |
| 286 | Breaking lock | 0x55 | !54 | 38, isAtLocation | - |
| 133 | Get out of cage | 0x74 | !79 | !54 | - |
| 256 | Get out of cage | 0x74 | !79 | - | - |
| 207 | Escape cage | 0x74 | !79 | !54 | - |
| 81 | Bashing door | 0x21 | !54, 56, 52 | !70, !128, hasWeaponEquipped, 57 | - |
| 226 | Bashing door | 0x21 | !54, 56, 52 | !70, !128, hasWeaponEquipped, 57 | - |
| 95 | Repairing | 0x1 | !56, !71 | 38, isAtLocation, !26 | - |
| 125 | Engineer | 0x1 | - | - | 2 |
| 213 | Lifting/Snatching | 0x1 | 48 | 80, 27, !26, 7, isAtLocation | - |
| 240 | Capture Target | 0x1 | 48 | 95, 113, 80, 27, !26, 7, isAtLocation | - |
| 225 | Lifting/Snatching Order | 0x1 | 48 | 80, 27, !26, isAtLocation | - |
| 246 | Kidnapping | 0x1 | 48 | 80, 27, !26, 7, isAtLocation | - |
| 68 | Lifting | 0x1 | 48 | 80, 27, !26, isAtLocation, 7 | - |
| 170 | Lifting and healing | 0x1 | 115 | !78, !22, 80, 27, !26, isAtLocation | - |
| 69 | Putting down | 0x1 | !48, !47 | 47 | - |
| 2 | Building | 0x1 | 2, !71 | 38, 51, isAtLocation, !26 | - |
| 96 | Demolishing | 0x1 | none | isAtLocation | - |
| 71 | Adding materials | 0x1 | 51 | 50, isAtLocation, !26 | - |
| 3 | Collecting item | 0x65 | 3 | 15, isAtLocation | - |
| 14 | Idleness | 0x75 | - | !162, !hasWeaponEquipped | - |
| 28 | Standing | 0x25 | !24, !25, !26 | !83 | - |
| 65 | Getting up | 0x25 | !162 | 45 | - |
| 52 | Waking up | 0x65 | - | 45 | - |
| 147 | Stumbling | 0x21 | - | 45 | - |
| 6 | Equipping weapon | 0x65 | hasWeaponEquipped | !me swim, 38 | - |
| 264 | Equipping crossbow | 0x65 | hasWeaponEquipped | !me swim, 38 | - |
| 7 | Sheathing weapon | 0x65 | !hasWeaponEquipped, !hasWeaponEquipped, !hasWeaponEquipped | - | - |
| 269 | Fixing Legs | 0x45 | !103 | 38, 23, !me swim, !39, !hasWeaponEquipped | - |
| 25 | First aid | 0x45 | !22 | 38, 23, !target swimming, 42, isAtLocation, !hasWeaponEquipped | - |
| 249 | Splinting | 0x45 | !152 | 38, 151, !target swimming, 42, isAtLocation, !hasWeaponEquipped | - |
| 60 | Repairing | 0x45 | !133 | 38, 132, !target swimming, 42, isAtLocation, !hasWeaponEquipped | - |
| 58 | Medic | 0x45 | - | - | !22 |
| 250 | Splint Rigging | 0x5 | - | - | !152 |
| 57 | Robotics | 0x45 | - | !39 | !133 |
| 62 | Standing still | 0x75 | - | !me swim, !39 | - |
| 64 | Stand still dammit! | 0x45 | 42 | !target swimming, !16 | - |
| 237 | Worshiping | 0x41 | - | - | target worshiped |
| 236 | Worshiping | 0x41 | target worshiped | !hasWeaponEquipped, !47 | - |
| 131 | Looting food | 0x1 | - | - | 68 |
| 259 | Picking up food | 0x71 | 149 | - | 3 |
| 277 | Fetch | 0x20 | 149 | - | 3 |
| 278 | Playing 'Limbs' | 0x20 | !149 | - | - |
| 279 | Limb Jealousy | 0x20 | - | - | 28 |
| 243 | Getting food | 0x61 | - | - | 149 |
| 244 | Grabbing food | 0x61 | 149 | !12, 82, isAtLocation | - |
| 8 | Finding weapon | 0x45 | 4 | - | 3 |
| 177 | Looting the dead | 0x45 | - | - | 3 |
| 212 | Confiscating goods | 0x45 | - | - | 3 |
| 26 | Looting | 0x45 | !0 | isAtLocation | - |
| 238 | Foraging animals | 0x1 | - | 82 | 148 |
| 241 | Looting resources | 0x5 | 148 | isAtLocation | - |
| 35 | Running away | 0x61 | !39, 6 | 60, !26 | - |
| 280 | Running away | 0x61 | - | 60, !26 | - |
| 128 | Retreating | 0x63 | - | !26 | - |
| 127 | Retreating fast | 0x63 | 95 | !26 | - |
| 19 | Going home | 0x61 | 18 | - | isAtLocation |
| 59 | Get ready | 0x65 | 37 | !26, hasWeaponEquipped | - |
| 4 | Attacking | 0x41 | 6*, 7 | !target swimming, !me swim, 27, 60, 90, 59, 37, !69, 41 | - |
| 262 | Shooting | 0x1 | 6*, 7 | !me swim, !iAmBeingMeleeAttacked immediate, 161, !26, hasWeaponEquipped | - |
| 263 | Shooting | 0x1 | 7 | !me swim, !iAmBeingMeleeAttacked immediate, 161, !26, hasWeaponEquipped | - |
| 266 | Shooting | 0x1 | 7 | !me swim, !iAmBeingMeleeAttacked immediate, 161, !26, hasWeaponEquipped | - |
| 228 | Taking out | 0x1 | - | !target swimming, 27, 60, 90, 59, 38, !69 | - |
| 227 | Attacking | 0x20 | 6*, 7 | 27, !78, 60, 90, 59, 37, !69, hasWeaponEquipped, 41 | - |
| 13 | Attacking attackers of | 0x61 | !16, !39, !12* | - | 7 |
| 34 | Attacking trouble makers | 0x21 | !29 | - | 7 |
| 149 | Turret guard | 0x1 | 6* | 38 | using target turret |
| 222 | Turret home guard | 0x1 | 6* | - | using target turret |
| 146 | Turret gunner | 0x1 | using target turret*, using any turret | 38, !47, !iAmBeingMeleeAttacked immediate, 2, 93, !hasWeaponEquipped, isAtLocation | - |
| 235 | Turret gunner | 0x1 | 7 | using any turret | - |
| 234 | Turret guard | 0x1 | 6*, !39, !12* | 38 | using target turret |
| 101 | Assault | 0x61 | - | !47 | 7 |
| 248 | Attacking Squad | 0x61 | - | !iAmBeingMeleeAttacked general, !47 | 7 |
| 165 | Stalking | 0x1 | - | - | - |
| 103 | Diplomatting | 0x1 | 76 | !101, 131 | - |
| 129 | Approaching fast | 0x1 | 76 | !101, 131 | - |
| 159 | Talking | 0x41 | isDialogDelivered | isAtLocation | - |
| 161 | Talking | 0x55 | isDialogDelivered | - | - |
| 12 | Talking | 0x45 | none | isAtLocation | - |
| 102 | Making announcement | 0x41 | none | isAtLocation | - |
| 164 | Following and talking | 0x41 | none | !26, !iAmBeingMeleeAttacked immediate, 28 | - |
| 188 | Working the slaves | 0x1 | none | - | isDialogDelivered |
| 194 | Selling slaves | 0x1 | !155 | - | isDialogDelivered |
| 218 | Selling slaves | 0x1 | !155 | - | isDialogDelivered |
| 192 | Delivering slaves | 0x3 | - | !26, atDestinationTown (36) | - |
| 158 | Shooing | 0x41 | !strangers in house | 107, !130 | isDialogDelivered |
| 283 | Shooing | 0x41 | !strangers in house | 107, !130 | isDialogDelivered |
| 17 | Protection | 0x61 | - | !16, !22 | - |
| 16 | Attacking enemies | 0x61 | - | - | 6 |
| 41 | Fighting for master | 0x21 | - | - | 6 |
| 21 | Attacking others | 0x61 | - | - | 7 |
| 144 | Home territory aggression | 0x61 | - | - | 6 |
| 32 | Self preservation | 0x65 | !iAmBeingMeleeAttacked general | - | !39 |
| 45 | Bodyguard | 0x61 | - | !16, !39 | - |
| 44 | Following | 0x61 | 28 | !16, 60, 90, 59 | - |
| 253 | Following | 0x61 | 28 | !7, 60, 90, 59 | - |
| 40 | Following | 0x61 | 28 | !7, !16, 60, 90, 59 | - |
| 141 | Following leader | 0x61 | - | 60, 90, 59, !26 | - |
| 171 | Following master | 0x61 | - | - | - |
| 31 | Staying close | 0x61 | - | !7, !16, 60, 90, 59 | - |
| 289 | Staying close | 0x20 | - | !7, !16, 60, 90, 168 | - |
| 166 | Restraining | 0x41 | 134, !124 | 38, isAtLocation, 118, 7 | - |
| 181 | Stripping weapons | 0x41 | 118 | 38, isAtLocation, 7 | - |
| 182 | Processing slave | 0x1 | 120 | isAtLocation, 134, 42 | - |
| 183 | Watching slaves | 0x1 | - | - | 120 |
| 260 | Watching for new slaves | 0x1 | - | - | 120 |
| 167 | Capturing slave | 0x1 | - | - | 134 |
| 174 | Ordering slaves | 0x1 | 116 | 38, 125, 134, isAtLocation | - |
| 173 | Gathering slaves | 0x1 | - | - | 116 |
| 217 | Gathering slaves for shipping | 0x1 | - | - | 116 |
| 245 | Gathering unholy slaves | 0x1 | - | - | 116 |
| 187 | Obedient Slave | 0x75 | none | - | - |
| 168 | Carrying slaves | 0x1 | - | - | 115 |
| 169 | Putting down | 0x1 | - | !47 | - |
| 15 | Protect allies | 0x61 | - | - | !12 |
| 288 | Protect allies | 0x61 | - | - | !12 |
| 143 | Protect close allies | 0x61 | - | - | !16 |
| 30 | Holding position | 0x75 | - | - | isAtLocation |
| 51 | Stand at node | 0x61 | 31 | isAtLocation | - |
| 20 | Shopkeeper | 0x41 | - | - | 31 |
| 38 | Static guard | 0x61 | - | !47 | 31 |
| 268 | Static guard indoors | 0x61 | - | !47 | 31 |
| 157 | Static town guard | 0x61 | - | !47 | 31 |
| 47 | general node | 0x1 | - | - | 31 |
| 42 | Getting a weapon | 0x45 | - | 38, 4 | - |
| 176 | Blood tracking | 0x61 | - | !26, 60 | - |
| 22 | Patrolling | 0x21 | - | !26, 60, !hasWeaponEquipped | - |
| 36 | Patrolling town | 0x21 | - | atDestinationTown (94), !47, !26, 60, !hasWeaponEquipped | - |
| 37 | Wandering town | 0x1 | - | !26, !hasWeaponEquipped | 31 |
| 118 | Shopping | 0x1 | - | 86 | (unnamed state 85) |
| 119 | Shopping | 0x1 | (unnamed state 85) | isAtLocation | - |
| 214 | Relaxing | 0x1 | - | 86 | 123 |
| 43 | Staying home | 0x61 | - | !26, !hasWeaponEquipped, 18 | 136 |
| 255 | Reigning | 0x41 | - | !26, !hasWeaponEquipped, 18 | 136 |
| 275 | Sitting around | 0x1 | - | !26, !47, !hasWeaponEquipped, 86 | 136 |
| 24 | Wandering | 0x21 | 86 | - | isAtLocation |
| 39 | Wandering trader | 0x1 | - | !hasWeaponEquipped, 32, atDestinationTown (36) | - |
| 55 | Recruiting | 0x1 | - | - | isAtLocation |
| 53 | Travelling | 0x61 | atDestinationTown (36) | !26, 32 | - |
| 130 | Travelling quickly | 0x61 | atDestinationTown (94) | !26, 32 | - |
| 215 | Mission formation | 0x61 | 131 | !26 | - |
| 5 | Attacking target | 0x61 | 7 | !target swimming, !78, 37, !69 | - |
| 61 | Attacking target unprovoked | 0x61 | 7 | !target swimming, !78, 37, !69 | - |
| 150 | Prospecting | 0x41 | - | !me swim | - |
| 97 | Training | 0x1 | - | 38, 73, isAtLocation | - |
| 153 | Going to bed | 0x41 | - | !strangers in house P | 83 |
| 239 | Going to bed | 0x41 | - | !strangers in house, 87 | 83 |
| 98 | Sleeping | 0x41 | 72, 83 | !130, 73, !hasWeaponEquipped, !47, isAtLocation | - |
| 258 | Sleeping | 0x41 | - | !130, 73, !hasWeaponEquipped, !47, isAtLocation | - |
| 175 | Sleeping on ground | 0x61 | 72 | 6, !29, !95, !hasWeaponEquipped, !47 | - |
| 261 | Hiding | 0x61 | 72 | 6, !29, !hasWeaponEquipped, !47 | - |
| 99 | Put in bed | 0x1 | 77 | 73, 47, isAtLocation | - |
| 116 | Getting out of bed | 0x41 | !83 | 45 | - |
| 208 | Getting out of bed! | 0x41 | !83 | 45 | - |
| 257 | Getting out of bed | 0x41 | !83 | 45 | - |
| 105 | Find and rescue | 0x1 | - | - | 48 |
| 148 | Find and rescue | 0x1 | - | - | 48 |
| 106 | Find and put in bed | 0x1 | - | - | 77 |
| 100 | Sleeping | 0x41 | 72 | - | - |
| 142 | Find and rescue leader | 0x1 | - | 101 | 48 |
| 135 | Kill random prisoner | 0x1 | - | - | !98 |
| 134 | Kill prisoner | 0x1 | !98 | hasWeaponEquipped, isAtLocation | - |
| 139 | Eat random prisoner | 0x21 | - | - | 135 |
| 282 | Dinner time | 0x21 | - | - | 135 |
| 230 | Eat corpse | 0x61 | - | - | 135 |
| 233 | Eat body | 0x61 | - | - | 135 |
| 232 | Find crops | 0x61 | - | - | !am hungry |
| 231 | Eating crops | 0x61 | !am hungry | farm has food, isAtLocation | - |
| 220 | Eat prisoner | 0x61 | 135 | 142, !47, !hasWeaponEquipped, isAtLocation | - |
| 196 | Beat prisoner | 0x1 | 7 | 78, hasWeaponEquipped, isAtLocation | - |
| 136 | Disposing of corpse | 0x1 | 100 | 99, isAtLocation | - |
| 138 | Find corpses | 0x41 | 99 | - | 48 |
| 137 | Corpse disposal | 0x1 | - | 99 | 100 |
| 107 | Imprisoned | 0x55 | 79 | 73, isAtLocation | - |
| 108 | Put in prison | 0x1 | 81 | 73, 47, isAtLocation | - |
| 112 | Find and put in cage | 0x1 | 154 | !99 | 81 |
| 281 | Find and put in cage | 0x1 | 154 | - | 81 |
| 172 | Getting in my cage | 0x55 | - | - | 79 |
| 211 | Freeing prisoner | 0x1 | - | - | !78 |
| 276 | Liberating prisoners | 0x1 | - | - | !78 |
| 110 | Release from prison | 0x1 | 0, !78 | 125, !73, isAtLocation | - |
| 203 | Arresting | 0x1 | 129 | 7, 118, 48 | - |
| 204 | Bounty hunting | 0x1 | - | - | 129 |
| 223 | Remove Home Intruder | 0x1 | - | !47 | 48 |
| 224 | Intruder out | 0x41 | 137 | 47, 60 | - |
| 273 | Remove Intruder | 0x1 | - | !47 | 48 |
| 274 | Throwing out | 0x41 | 164 | 47, 60, 90 | - |
| 209 | Investigating | 0x1 | !130 | 86 | - |
| 210 | Investigating | 0x1 | !130 | 86 | - |
| 132 | Find and kidnap | 0x1 | 153 | !47 | 48 |
| 254 | Kidnapper | 0x1 | none | 153, 154 | - |

## StateType ids

**Observed** (registry `FUN_140610250`, one `FUN_140610170` call per id; names are the strings passed; the names of the other ids were re-read
from the decompile and agree with this table, except that the decompile shows no registration call for ids 0, 2, 3, 6, 13 and
20, whose names here come from the disassembly). No registration call was found for ids 8, 9, 10, 11, 14, 19, 21, 30, 34, 35, 44,
49, 61, 75, 96, 119, 138, 170; ids 33 and 85 are registered with an empty name.

Evaluators of the states the order step and job pass ask (`RowStates`; **Verified**, each id's registry thunk followed in the 1.0.68 exe, then the
function read): 0 and 135 AI slot 10 `FUN_140641540`, false; 1 AI slot 11 `FUN_1405a2450` (the walk's arrival, [planner](#planner)); 2 `FUN_140596b20`, a
building target's slot 97 false (a door's broken byte `+0x3b6`) and its complete byte `+0x160`; 7 `FUN_14099a5a0` (`CharacterFacts.TargetDown`); 47
`FUN_140598d20` (carrying, `+0x348`); 48 `FUN_14059a300` (carrying the target); 77, 81 and 100 `FUN_14060e5c0` (!47); 52 `FUN_1405a3ad0` (the door's
state 1 open, or 2 opening past 0.8, `DAT_141693ea8`); 54 `FUN_1405a00c0` (locked, not broken, level 1 or more); 56 `FUN_1405a3a10` (broken); 71
`FUN_140598d60` → `FUN_1400f6b70` (built `+0x164` below the target `+0x188`); 78 `FUN_1405a1cc0` (the target's `+0x2f8` 2, caged); 79 `FUN_140599570` (own
`+0x2f8` 2); 83 `FUN_140599540` (`+0x2f8` 1 with a bed); 99 `FUN_1405a14e0` (the carried character's dead byte `+0x5bc`); 114 `FUN_1405a1f00` (the worn
shackles locked); 123 and 136 false; 16 `FUN_14059de10` (the target's immediate-threat flag `+0x2b0`), 39 the same of itself; 70 `FUN_1405a3c10` and 28 `FUN_1405a3080`
only for a target that resolves to nothing (false), and 73 false for a site that does ([vanished targets](#precedence)).

| id | name |
|---|---|
| 0 | `none` |
| 1 | `isAtLocation` (`FUN_1405a2450`, **Verified**): of a point: false at the zero point; true when the mover is done (`FUN_14065edb0`: no path, or path state 1 and not moving), or within flat squared distance 144 (`DAT_1416ad830`) and height 20 (`DAT_141683188`); Meitou: evaluated for an order's point (no path or path flags, or that box) |
| 2 | `isBuildingComplete` |
| 3 | `isSubjectInInventory` (`FUN_14059ce30`, **Verified**): the item is in the inventory or held, or resolves to nothing; Meitou: the order keeps the item itself (`GroundPick`): still on the ground false, topped up into a stack (no units left) true, else whether it is in this character's inventory or mouth, so one another took is false |
| 4 | `hasWeapon` |
| 5 | `hasWeaponEquipped`: a weapon in hand that is not ranged (`FUN_140596a30`, **Verified**); an unarmed person's 6 Equipping weapon puts its fists in hand, which count ([locks](locks.md#cutting-and-breaking-285--185-cut-286--186-break) "Weapon in hand"; also for 157); Meitou `CharacterCold.FistsDrawn` |
| 6 | `isNoEnemiesInVicinity` |
| 7 | `isTargetDown` |
| 12 | `isAlliesFighting`: `FUN_14099a350` (**Verified**) true when any sensed ally (sense filter 1, 8) scores above 0 in the fight threat `FUN_14099a190` ([combat goals](#combat-goals)). Row 244 needs it false. Meitou: `AiSystem.AlliesFighting`, asked only by the food errand (`TownDutySystem`); the planner leaves the state false (rows 13, 15, 288, 234 have their own finders) |
| 13 | `isTargetEnemy` |
| 15 | `isItemLootable` |
| 16 | `isAggressionTowards` |
| 17 | `AM_IDLE` |
| 18 | `isAtHome` (`FUN_1409996a0`, **Verified**): takes the building the character is inside (Character vfunc `0x1d8`, slot 59, which standing on a roof keeps), else outdoors its town (vfunc `0x330`), and checks whether that handle appears in `Ownerships +0x58` (false when neither handle is set). Meitou (`PlanContext.AtHomeBuilding`): inside `Home` or `OwnHome` (`Sight.LocationBuildingOf`), or within 20 units (at least 60 and 30 past the farthest piece when nest-camp furniture stands around the home, as for a ruin's `nest housecamp`, whose pieces can scatter past its `size radius`) |
| 20 | `noneR` |
| 22 | `needsFirstAid` |
| 23 | `haveFirstAidKit`: the items or the worn backpack hold a kit of class 1 (`FUN_140598860`, **Verified**; charges not tested) |
| 24 | `isCrouching` |
| 25 | `isLyingProne` |
| 26 | `IS_CROUCHING_OR_LYING` (`FUN_140599e90`, **Verified**): false when crippled (vfunc `0x360`); else true at posture 1, 2 or 3 (staying low, crawling, playing dead), or AI-sub-object byte `+0x49` set, or Character `+0x2f8` is 1 (bed), or Character byte `+0x278` set (the two bytes unidentified, not modelled). Meitou: `CharacterFacts.CrouchingOrLying`, shared by the planner and the slave delivery (crawling and incapacitated stand in for crippled; a knocked-out character is posture 4, not counted) |
| 27 | `isMovementAllowed` ([range](#perma-jobs)) |
| 28 | `isNearTo` |
| 29 | `isGeneralAggressionLevel` |
| 31 | `atNode` |
| 32 | `hasDestinationTown` |
| 33 | (empty name string) |
| 36 | `atDestinationTown` |
| 37 | `isReadyForAction` (`FUN_140998550`, **Verified** decompile): a living character that can use an arm (medical `+0x165` or `+0x166`) with a melee weapon in hand (state 5), and either upright (prone state vfunc `0x368` 0 and state 26 false) or crippled (vfunc `0x360`). State 26 is true in a bed, so a character lying in one is not ready; the planner reaches 37 through row 59 Get ready (`!26`) <- 28 Standing (`!83`) <- 116 / 208 / 257 (`45`) |
| 38 | `hasOneWorkingArm` |
| 39 | `isAggressionTowardsMe`: the state-16 evaluator `FUN_14059de10` asked of the character itself, i.e. its byte `+0x2b0` (the immediate-threat flag of 158, [combat](combat.md)); the thunk was followed in the exe, an override branch on a global lookup is **Unknown** (**Observed**) |
| 40 | `isWithin10Meters`: as 41 with 100 (thunk `FUN_1405a32b0`, `DAT_141683250`; **Verified**, exe bytes). Meitou `AiSystem.Within10Meters` |
| 41 | `isWithin50Meters` (thunk `FUN_1405a3290` -> `FUN_1405a3080`, **Verified**, exe bytes): the ground-plane distance to the target strictly under 500 (`DAT_14168dcf4`; world units are decimetres, so the names are in metres); a position target (type 0xb) also needs a height difference under 50 (`DAT_141683170`); a type 0xd target uses 3000 instead (`DAT_1416ce4b0`). Meitou `AiSystem.Within50Meters` |
| 42 | `targetStandingStill` |
| 43 | `iAmDown` |
| 45 | `canGetUp` (`FUN_140598c20`, **Verified** decompile): the medical unconscious (`+0x161`) and dead (`+0x164`) bytes clear, the starvation knock-out test `FUN_140644320` false (hunger under 0.1, or under a toughness-dependent level once per refractory period) and not carried (`+0x3d4`). Meitou holds it true (`PlanContext.Holds`) |
| 46 | `isAtLocation` |
| 47 | `IS_CARRYING_SOMETHING` |
| 48 | `IS_CARRYING_TARGET` |
| 50 | `hasBuildingMaterials` |
| 51 | `buildingHasBuildingMaterials` |
| 52 | `DOOR_IS_OPEN` |
| 53 | `DOOR_IS_OPEN_HERE` |
| 54 | `isDoorLocked` |
| 55 | `DOOR_IS_LOCKED_HERE` |
| 56 | `DOOR_IS_BROKEN` |
| 57 | `AT_LOCATION_BUILDING_DOOR` |
| 58 | `AT_CURRENT_LOCATION_BUILDING_DOOR` |
| 59 | `DESTINATION_IS_ACCESSIBLE`: `FUN_140597030` with default false; 168 the same with default true (**Verified**). The building is the target's (a character's indoor building, vfunc 0x1d8), else with no target the mover's destination building (`_destinationInsideBuilding`, `FUN_140793230`); none, or the one the walker is in: true; a door of that building (`imADoor`, its `DoorStuff` parent the building): true; an animal it keeps out (AI slot 101 false and no `allow animals`, `FUN_140547500`): the default; else `hasAnOpenDoor`. Meitou: `PlanContext.Accessible` in the main planner, the door chain (85, 72, 78, 81; 285, 76 where restricted rows are open) folded in by the repertoire and `LockSystem.WayThrough`; [locks](locks.md#locked-doors-on-the-way) |
| 60 | `LOCATION_IS_ACCESSIBLE` |
| 62 | `machineHasEmptyInputs` (`FUN_1405974e0`, **Verified**): a building target has an empty input, [Blocked output](buildings-production.md#blocked-output) |
| 63 | `isMachineOutputFull` (`FUN_1405a2ba0`, **Verified**): building slot 175, status `+0x468` == 1 for the production family; Meitou: evaluated for a machine target |
| 64 | `isMachineJammed` (`FUN_1405a2e60`, **Verified**): 62 or 63 of a building target (63 alone for another hand); asked only by rows 91 and 90 (no data starts them); Meitou: evaluated for a machine target |
| 65 | `isAnyMachineJammed` (`FUN_1405a2f00`, **Verified**): the 64 test over a hand list of the AI ; not wired in Meitou |
| 66 | `haveSomeResourcesFrom` |
| 67 | `haveSomeResourcesFor` |
| 68 | `HAVE_SOME_LOOT_FROM` (evaluator `FUN_140597530`, state 66's, **Verified** `FUN_140610250`: [state evaluators](buildings-production.md)) |
| 69 | `isRouteTraceBlocked` |
| 70 | `isObjectMine` |
| 71 | `isBuildingDamaged` (`FUN_140598d60` -> slot 101 `FUN_1400f6b70`, **Verified**): `progress < target` (`+0x164 < +0x188`) on a `Building` (`DoorStuff` inherits `Building` with `complete = 1`, `FUN_14029fb40`); Meitou `RowStates.BuildingDamaged` checks both complete `BuildSite`s and door fixtures (`DoorProgress < 1`) |
| 72 | `isFullyRested` (**Verified**, evaluator `FUN_1405a0610` from the registry's id-0x48 call): of the character target, else the character itself (`FUN_140643cd0`); false for one whose faction is not the player's (faction `+0x250`), so an NPC's rows 98, 100, 175 and 261 are never done and their goals run in their hours; for the player's faction, true when the MedicalSystem's (Character `+0x458`) float `+0xb0` is above 0.9 (the upper half of `DAT_14168a258`). The field (**Verified**, the medical update `FUN_140644e60`, disassembled at `0x140644f9b`): starting at 100, for each part with no replacement limb (`+0x28` null) and the flag `+0x7c` of its vfunc-0xd0 object clear, a part whose (h - s) x 100 / M (M = base x mult x scale - wear, [character-stats](character-stats.md)) is below the running value stores its raw h - s (the exe compares a percentage and stores the raw value); the result x 0.01, snapped to 1 above 0.999. Bandage and rig are not counted. Meitou: `MedicalState.RestedLevel`, `RowStates.FullyRested` |
| 73 | `machineHasFreeOperatorSlot` |
| 74 | `isEnemyForceDefeated` |
| 76 | `isMessageDelivered` (`FUN_140792190`, **Verified**): no Dialogue object (Character +0x280), else `FUN_140673830(dialogue, 2)`: the Dialogue's per-event map (+0xf8) holds event 2, the status town stored there equals the character's current one (Character vfunc 0x78: status +0x88; not compared while it has none), its conversation has ended (+0x148) and it has no chained speaker (+0x2c0). Event 2's entry is written as an ANNOUNCEMENT conversation ends (`FUN_140674830`) and when the player's talk takes over one still running (`FUN_140684320`); nothing clears it, and no save code reads or writes it. Meitou: `DialogueSystem.MessageDelivered` |
| 77 | `isCarriedDudeInBed` |
| 78 | `TARGET_IS_IMPRISONED` |
| 79 | `I_AM_IMPRISONED` |
| 80 | `isCarryingArmOK` (evaluator `1405c7930`, **Verified**): the character's medical byte `+0x166`, the left arm works; failure line "My arm is messed up too badly to lift anything." Meitou: `PlanContext.Holds` (`CarrySystem.LeftArmUsable`) |
| 81 | `CARRIED_DUDE_NOW_IN_CAGE` |
| 82 | `gotInventoryRoomForResources`: `FUN_14059bd80` (**Verified**) true when the looker's inventory has room for the target's item type, else its worn backpack has, else the animal-carry path (`FUN_14042ee50`); its failure line is "I don't have space to pick that up!". Row 244 needs it to start; so does 247, the builder's fetch ([no room](buildings-production.md#material-delivery); Meitou `ConstructionSystem.NoRoomToFetch`). Meitou: `Inventory.HasRoomFor`, tested before an NPC food run starts (`TownDutySystem.FoodFits`) and, on the item the take picks, before a player-side one (`TownDutySystem.TakeFits`); with Fixes "Eat from a food store with a full bag" a store that holds a meal counts as room for a hungry character ([optional-fixes](../optional-fixes.md#full-bags-cannot-eat-from-a-food-store)) |
| 83 | `isInBed` |
| 84 | `isAtAShop` |
| 85 | (empty name string) |
| 86 | `atATown` |
| 87 | `allDoorsLocked` |
| 88 | `isInsideTargetBuilding` |
| 89 | `haveSomeResourcesFromThisMachineButWantThemGoneIfPossible` |
| 90 | `DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS` |
| 91 | `AT_LOCATION_FORTIFICATION_GATE` |
| 92 | `isEnemy` |
| 93 | `BUILDING_HAS_POWER` (evaluator `FUN_140596ab0`, **Verified**): false unless the target is an object (kind 0) found as a building; true for a building class (+0x198, slot 0x358) below 2; else `FUN_140299370` ([power](buildings-production.md#power): the town's generators, or its batteries in battery mode; a machine drawing nothing passes), so not the granted share. Failure line "It needs electricity."; a player order's first unmet condition gives its line (`FUN_140610020` via `FUN_14051a0a0`, said by Character vfunc 0x2d8 from `FUN_140510920`). Rows 87, 221, 146 need it. Meitou: `ProductionSystem.Powered` (operate and turret orders refused with the line; jobs skipped); `RowStates` evaluates it for an order's site (`MachinePowered`), so a running operate or turret order whose power goes ends and leaves the queue without a line |
| 94 | `atDestinationTown` |
| 95 | `isAtHomeTown` (`FUN_140997fe0`, **Verified**): my status town `+0x88` is set and its vfunc `0x2c0` (`Town::hasResidentHQ`, `FUN_140952060`) accepts my faction: the town's own faction, or one of its set `+0xe8`, which the town's population fills with the `faction` of each resident it houses (`Town::_setMainResident`, `FUN_14092e4b0`) and of each of its `bar squads` entries (`FUN_1409fcd20`), the town's own for a template with none; the set is saved as the town state's `factions here<i>` (`TownBase::loadState`, `FUN_14036fc30`, clears and refills it). It does not ask the squad's home town, so a homeless squad has it in any town of its faction. Meitou: `AiSystem.AtFactionTown` (the planner and the arrest), the set read from the town's living squads, a slaver's slaves left out: they are no `residents` entry of the town (**Verified**: `FUN_14092e4b0`'s callers; **Observed**: two saves of the original list no Outlaw among the `factions here` of Heft and Trader's Edge, where pens of Outlaw slaves are at home), so a slave bought free in the pen's town runs off (#4344) |
| 97 | `CAGES_ARE_ALL_FULL` |
| 98 | `MACHINE_OCCUPANT_IS_ALIVE` (`FUN_1405a1940`, **Verified** decompile): of a hand that resolves to a character, not dead (`+0x5bc`); of a building hand (object, kind 0), the same of its first occupant (vfunc `0x300`'s list), true with none; true for any other hand, none or unresolvable. So 135's effect `!98` does not hold on a fresh candidate, whose hand is empty, and 135 plans. Meitou: `PlanContext.Holds` (true), the kill duty's target in `CaptiveGoals` |
| 99 | `isCarriedDudeDead` |
| 100 | `CARRIED_DUDE_NOW_IN_DISPOSAL_MACHINE` |
| 101 | `isLeaderDown` |
| 102 | `isSquadmatesFighting` |
| 103 | `myLegsAreMessedUp`: false when a leg slot is a stump; else true when a leg part is down (`FUN_140644450`) and the KO point is under its max health less stun (`FUN_1409980c0`, **Verified**; the two leg parts, Meitou: parts with a leg collapse part) |
| 104 | `using target turret` (`FUN_140997d30`, **Verified** by disassembly): always false |
| 105 | `isMachineOutputEmpty` |
| 106 | `machineHasFullInputs` |
| 107 | `I_AM_INSIDE_TARGET_BUILDING` (`FUN_14059a4b0`, **Verified**): false outdoors; else the building the character stands in is the target's (an object target, a door or part by its building), with no object target its squad's home (`FUN_1407956a0` `+0x38`) |
| 108 | `strangers in house` (`FUN_14060e5e0`, **Verified**): the stranger finder above 0, see [stranger states](#stranger-states) |
| 109 | `isDialogDelivered` |
| 110 | `isDialogDelivered` |
| 111 | `AT_LOCATION_BUILDING_DOOR_INSIDE` |
| 112 | `DOOR_IS_LOCKED_AND_IM_INSIDE` |
| 113 | `targetAtATown` (`FUN_140508ab0`, **Verified**): for a character target (hand type 1) the `+0x88` of its `+0x1a0` object is set (read as its status town, **Observed**), whatever town; a type 0x5b target resolves another way ; any other target: false |
| 114 | `isWearingShackles_locked` |
| 115 | `IS_CARRYING_TARGET_HEALTHY` |
| 116 | `TARGET_IS_MY_SLAVE` |
| 117 | `TARGET_HAS_BEEN_LOOTED` |
| 118 | `TARGET_IS_UNARMED` |
| 120 | `TARGET_LOOKS_LIKE_A_SLAVE` |
| 121 | `CARRYING_EXCESS_LOOT` (`FUN_14059b7b0`, **Verified**): true when the AI's inventory (`AI+0x308`) holds an item passing the stolen predicate `FUN_14079e550` ([carry-loot](carry-loot.md#stolen-ownership)), else when the worn backpack's inventory (`FUN_1405cb320`, the CONTAINER in the back slot) does. The collector `FUN_140748d40` passes a constant strict = 1 to `FUN_140748bc0`, so the second call's 0 is not forwarded (**Observed**, decompiled signature). The list holds a bag lying in a grid as one item, not what it holds, and never the worn backpack itself, whose section is a container slot (`FUN_140749720`, section flag `+0xb4`; **Verified**). The only row naming it is 184 |
| 122 | `hasTools` |
| 123 | `IS_WORKING`: 123 and 136 share the evaluator thunk `0x14002fb1c`, which jumps to `0x1405974d0`, whose bytes are `32 c0 c3` (return false; **Verified**, installed `kenshi_x64.exe`). So 87's and 221's list A never holds and 189 / 190 (effects 123 / 136) always plan their row. Meitou: false |
| 124 | `isTargetEscapee` |
| 125 | `TARGET_IS_CONSCIOUS` (`FUN_14099a480`, **Verified**): a character target not down (carried, ragdolled), unconscious or dead; a non-character target true, none false; no row provides it |
| 126 | `AT_LOCATION_BUILDING_DOOR_OUTSIDE` |
| 127 | `DOOR_IS_LOCKED_AND_IM_OUTSIDE` |
| 128 | `isAlly` |
| 129 | `TARGET_IS_ARRESTED` |
| 130 | `ALARMS_IN_THE_VICINITY` |
| 131 | `atPackageTarget` (`FUN_140506d30`, **Verified**; row 215's list A): true without a platoon (AI `+0x10`). The target is the platoon's package target (`FUN_140796120`): the override package's (`+0x210`, the campaign phase package; `Package_WarBase` `FUN_14028fb10`: its mission target `+0x30`), else the campaign's (war manager vfunc 0x88), else the running package's vtable +0x8 (base `FUN_1402859e0`: the campaign's, else the mission target `+0x30`; `Package_Refugee` `FUN_140288dc0`: a broken one's mission target, else its mission town `+0x10`), kind 1 for a character hand, else 0. Kind 0: unresolved true; a town with gates (vfunc 0x2f0, `hasGates`) within 250 (squared 62500, `DAT_1416e3460`) of its waypoint point (vfunc 0x38) flat; else within 0.4 (`DAT_141696c90`) of its radius (`FUN_140926d50`, false for an object of type 8 LOCATION). Kind 1: unresolved, within 150 (22500) of the hand's point (the package hands leave it at the origin); state 90 false: within 1.1 (`DAT_14169bb44`) of the target's town radius; the same indoor location: true; `FUN_140597030(target, false)` true (outdoors included): true; else within 100 (10000, `DAT_14168dae4`) of A + (A − B) × 3 (`DAT_14168a254`) of the target's building's first door. Meitou: `PlanContext.AtPackageTarget`, `AiSystem.PackageTarget` (campaign target town; a broken refugee's join squad's leader, else its mission town; the mission target, else a town contract's mission town), state 90 held true as everywhere |
| 132 | `haveroboAidKit` |
| 133 | `needsFirstAid_robot` |
| 134 | `isChained` |
| 135 | `TARGET_IS_EATEN` |
| 136 | `IS_WORKING_PRETEND`: as 123, always false |
| 137 | `INTRUDER_IS_OUTSIDE` (`FUN_140598ef0`, **Verified**): the intruder is the target, else the carried character; true with none, for an ally, or when it is outdoors (location type 0xb) and not carried by the asker (224's list A) |
| 139 | `me swim`: water state 3, deep water, and 0 when held in a bed or cage (`FUN_140598e90` over `FUN_1405c7fd0`, **Verified**) |
| 140 | `target swimming` |
| 141 | `strangers in house P` (`FUN_14060e640`, **Verified**): false when the building is public, else as 108; see [stranger states](#stranger-states) |
| 142 | `isTargetRestrainedOrKO` |
| 143 | `farm has food` |
| 144 | `am hungry` |
| 145 | `using any turret` (`FUN_140997d60`, **Verified** by disassembly): the character's turret hand `+0x258` names something (type `+0x260` not 0xb), written by the turret's operator slot 150 on every manning update. Meitou: `CharacterCold.Gunning` |
| 146 | `target worshiped` |
| 147 | `DITCHED_ALL_RESOURCES` |
| 148 | `LOOTED_STORABLE_ITEMS` |
| 149 | `gotAFoodItem` |
| 150 | `HAVE_SOME_BUILD_MATS` |
| 151 | `hasSplintKit` |
| 152 | `needsSplint` |
| 153 | `FINAL_GOT_A_KIDNAP_VICTIM` |
| 154 | `FINAL_FOUND_AND_PUT_CARRIED_IN_A_CAGE` |
| 155 | `iHaveSomeSlaves` |
| 156 | `hasWeaponEquipped`: a ranged weapon in hand (`FUN_140596a70`, **Verified**); 6 Equipping weapon draws only melee, 264 Equipping crossbow only ranged, else the fists (`FUN_140346c30`, state 5) |
| 157 | `hasWeaponEquipped`: a weapon of either kind in hand, 156 or 5 (`FUN_14060e540`, **Verified**); only 7 Sheathing weapon gives !157 |
| 158 | `iAmBeingMeleeAttacked immediate` |
| 159 | `iAmBeingMeleeAttacked general` |
| 160 | `isWithinMyBowRange` |
| 161 | `hasTwoWorkingArm` |
| 162 | `iAmProne` (`FUN_140598bf0`, **Verified**): the posture (Character vfunc `0x368`) is not 0 |
| 163 | `isBuildingDestroyed` |
| 164 | `INTRUDER_IS_OUTSIDE_GATES` (`FUN_140598fa0`, **Verified**): the intruder as 137's; true with none, for an ally or one in no town; in a town only when its `amInsideTownWalls` < 1 and the asker no longer carries it (274's list A) |
| 165 | `crowdLimit8` |
| 166 | `iHaveSufficientLockSkill` |
| 167 | `iHaveSufficientLockSkillForShackles` |
| 168 | `DESTINATION_IS_ACCESSIBLE_ANIMAL`: 59 with default true |
| 169 | `isMachineInputInvalid` |

## Stranger states

**Verified** (decompile: registrations `FUN_140610250`, evaluators `FUN_14060e5e0` / `FUN_14060e640`, finder `FUN_1408ced70`, public test `FUN_140599680`). 108 `strangers in house` is true when the finder returns above 0
(it returns 1.0 or 0); 141 `strangers in house P` is false first when the target's building is public, else the same finder. Goals 155, 197, 158, 283 and 239 read 108, goal 153 Going to bed needs `!141`
(the "153" in goal 132's list A is state 153, not this goal).
- **Public test** (`FUN_140599680`, **Verified**): the target as a building, replaced by the building its vfunc `0x1d8` names when that is not empty (**Observed**: a bed's house), else the blackboard home; none of either counts as public;
  then Building vfunc `0x290` (slot 82, `FUN_140548750`), which reads the building's flag `+0xc8`, the `public day` flag ([locks](locks.md)), of its parent when it has one. It also returns not public when the building's `+0xd8` is 1 or 0x22 and the "house locked" flag ([locks](locks.md#doors)) of the squad of a character it
  looks up is set (**Verified**: `FUN_140791ba0` then `+0xe8`; not modelled).
- **Finder**: 0 with no home. A target handed in that still stands in the home is kept, 1.0 (the goal finder hands in its current target; the evaluators hand in none). Else the first of two scans:
  - the resident's sensed characters tagged SENSE_NEUTRAL (bit 1) and none of bits 3 KO, 4 dead (`+0x5bc`, `FUN_1406215b0`), 7 NPC class 1 LAW_ENFORCEMENT or 2 MILITARY (status `+0xdc` of `+0x1a0`, Character vfunc 14 `FUN_1405e1ed0`; **Verified**), 9 imprisoned
    (mask 0x298; [tags](perception.md#sense-tags-who-is-an-enemy)) that stand in the home building, are up (Character vfunc 6, `isDown` false) and are not a chained slave of the resident's faction (`FUN_14032e2a0`: chained, owner faction the resident's);
  - only for a resident whose faction is not the player's (faction `+0x250` null): the player's characters in the home that are up, not chained slaves of the resident's faction, `+0x2f8` not 2 (not imprisoned) and either not sneaking (`FUN_1405c9750`: stealth mode and not in combat mode) or
    sensed (`FUN_140855960`, which for a sneaker passes when the resident has any sense record of it) - whatever their tag or class, allies too.
- **Meitou** (`AiSystem.Stranger`, the one finder: `AiSystem.StrangersInHouseP` for 141, `AiSystem.StrangersInHouse` for 108 = the same finder without the public test, so 155, 197, 158, 283 and 239 plan only with no stranger in the home, and the shoo of 158 / 283 takes whom it finds): the home is `CrimeSystem.HomeOf`; the public test reads `FixtureRegistry.IsPublic` on the home (the player's Open to public toggle, else the building's setup `public day`, else its saved/level `is public day`); the planner gives a finder row's list B no target, so the tested building is always the home.
  The first scan reads the resident's sense entries (`SenseBlock`, its tags; dead, law enforcement and military read from the character, which Meitou's tags leave out), the second the player's characters standing in the home by the grid, the lowest slot first; standing in the home is the building the sight map puts a character in, up is `CharacterFacts.Down` false, sneaking is `CharacterFacts.StealthMode`, sensed is `SenseBlock.Knows`. The kept target is the shoo errand's: it holds its stranger until it leaves the home, is knocked out or caged, and the finder passes over a stranger a shoo errand already holds (engine).

## Arrest and prison rows

Rules: [economy 11.5, 11.7](economy.md#115-bail-and-sentence). **Observed** (evaluators and TaskData hooks resolved from the exe's thunk bytes):
**Arrest chain** (**Verified**, the rows above and the state evaluators `FUN_1405a2290` / `FUN_14059a380`): goal 204's effect 129 TARGET_IS_ARRESTED is true when the target is imprisoned (Character `+0x2f8` = 2), or carried by a character of another faction. Its provider 203 Arresting (Task_Blank, no act; needs 7 target down, 118 TARGET_IS_UNARMED, 48 carrying the target) leaves three unmet needs, so the plan is a fight (row 4 / 5 / 61, state 7), then 181 Stripping weapons (provides 118; needs 38, 7, at location), then 68 Lifting (provides 48; needs 80, 27, !26, at location, 7): the only provider of 48, since 213, 240, 225 and 246 are flagged not-a-provider (`+0x40`, which the provider maps' builder `FUN_14060fe30` skips, **Verified**). 240 Capture Target (needs 95 at home town, 113 target at a town, 80, 27, !26, 7, at location; snatch byte set, [carry-loot](carry-loot.md)) is the order DA 29 gives instead ([economy 11.7](economy.md#117-arrest)). 118 holds when the target holds no weapon in hand and its category-0 inventory sections (`hip`, `back`) are all empty, locked items included; with it true at planning time 181 is left out. Armour and clothing stay on an arrested or caged character: the only whole-inventory strip (`FUN_14035aa20`) is `Task_ProcessNewSlave`'s (its vtable slot 2, no other caller; **Verified**, decompile and `vtables.txt`), so a uniform keeps its disguise level in a cage. Once carried by a stranger 129 holds and 204 is done: caging is the separate goal 112 / 281 of the carrier (desire below), not a step of the arrest. The orders 240 and 213 need no 118 (their list B above), so an ordered arrest lifts the target armed: no 181. Meitou: `ArrestSystem` runs the orders DA 29 and DA 10 / 30 / 40 give as the phases of an arrest (Fight = 7 by row 4, Lift = the order's 240 or 213, so a body another squad carries is snatched, with or without a free cage; Walk = the queued order 112), each task with the order's provenance (the fine is the dialogue's, not the chain's). Arrests are runtime state only: saves hold none, so no saved phase needs mapping. Goal 204 is an [engine goal](../simulation.md#arrest-and-jail) (`ArrestGoals`) that the chooser plans through this chain: its act-out is the plan's front work (the fight 4 / 262, 181 through the same `ArrestSystem.Strip`, or 68), and each ends the plan, as 203 does not act; a locked weapon left on the target keeps 118 false, so 181 is planned again. The bounty hunters' chase of a recognised bounty (`Hunt`) is not goal 204: it answers the event-44 dialogue with `DA_ATTACK_CHASE_FOREVER` ([economy 11.8](economy.md#118-bounty-spotting-and-bounty-hunters)). Town needs of DA 29's capture (**Observed**, from the rows and the [planner](#planner), not checked in the running game): order 240 is the front of the order queue and is planned again each update ([Precedence](#precedence)); its list B starts with 95 and 113, so a guard who stands outside a home town plans 127 Retreating fast (the only provider of 95) and one whose target stands in no town plans nothing (113 has no provider) and goes on with his package, the order staying queued. Meitou (`ArrestSystem` as the orders' owner, `IOrderOwner.CanRun` / `StillHolds`, `RunHome`; needs town data): until the guard carries the target, 113 failing blocks the order (it waits queued, its task ended and the fighters the target does not fight back called off), 95 failing makes the guard leave the fight the same way and run to his squad's home under the order. Hand-overs and goal 204 have no town needs.

| Id | Semantics |
| --- | --- |
| state 129 `TARGET_IS_ARRESTED` (`FUN_14059a380`) | target `+0x2f8 == 2` (imprisoned), or carried (`+0x3d4`) by a character of another faction; a non-character target: true while I carry it |
| state 78 `TARGET_IS_IMPRISONED` (`FUN_1405a1cc0`) | the target character's `+0x2f8 == 2` |
| goal 203 Arresting | desire = AI slot 32 (`FUN_140598a40`): 0 when status `+0x88` is null and the character's ownership town is set, else 1 |
| goal 204 Bounty hunting ("Arrest bounties") | desire = AI slot 33: the free-cage finder's result; target finder `FUN_14099bfc0` (a perceived bounty, the squad's short-term tag 7 or an enemy; uncarried, not imprisoned) |
| goals 112 / 281 Find and put in cage | desire `AI::scorePutCarriedDudeInCage` `FUN_1405a1140` (**Verified**): 0 unless the character carries (flag `+0x348`) a resolvable one; then `FUN_1405a0f10`, in this order: the status town `+0x88` unset 0.1 (`DAT_14167fad0`); the mission town of the blackboard's running package (`FUN_140507070` `+0x48` is the running package, its hand `+0x8`, compared by `FUN_1405944e0`) set and not that town 0 (the carrier's own package, not the carried body's town; Meitou `SquadTown.MissionTown`); an animal (vfunc `0x248`) 0; a law enforcer (`FUN_140599600`) carrying a character with no bounty with the AI's faction (`FUN_140854080` below 1) and a non-zero slave state (`FUN_1405c8aa0`) 1.4 (`DAT_14169bb48`); the carrier regarding it as friendly (vfunc `0x3f0`, 1) 0; dead (`+0x5bc`) 0.5 (`DAT_14167e8d8`); alive 2.0 (`DAT_141682ad0`). **Observed** (#3349's save, Fog Islands): with nests left out of that test a wandering fogman squad carried its captive in and out of a nest with free poles for good; with them it is on a pole within 800 ticks. Meitou: `TownDutySystem.CageDesire` is the goal's desire in the one chooser (`TownGoals`, [town duties](../simulation.md#town-duties)), times the cage finder's factor (`FUN_1408d0d30` gives 1.0, `DAT_14167c308`, with a free cage, else 0). Finder `AI::findOwnedFreeCage` (a free BF_CAGE). Both are Task_Blank rows with list A 154 and effect 81 (**Verified**, `FUN_140319a60` registration: only 112 gets the `!99` list B, `isCarriedDudeDead`; 281 has none), so a living carried body qualifies for either goal and a dead one only for 281. Data: 281 in the two "addon- law enforcement" and two fish resident packages |
| goals 137 / 138 Corpse disposal / Find corpses | 137: desire AI slot 43 `FUN_1406415a0` = 1.0 (`DAT_14167c308`); finder `FUN_1408d1090` (1.0 with a disposal, else 0); list B 99, effect 100 (**Verified**, registration in `FUN_140319a60`, stubs disassembled). 138: desire `FUN_140599480` = 0 on Hold (`+0x450` `+0x12b`) or while carrying (`+0x348`), else 1.0; finder `FUN_1408cfb00` (1.0 with a corpse); list A 99, effect 48 (**Verified**). So 138 lifts with no disposal in reach. 137 is never chosen fresh by a member carrying nothing: its effect 100 holds and +0x120 is set, so the scorer drops it ([finished tests](#finished-tests); **Verified**, Kenshi harness on a Rebirth save: the guards stay on 38 Static guard beside a dead body and the Corpse Furnace); only as the current goal, or while carrying, does it plan 138. Data: 137 in the cannibal packages, the law-enforcement add-ons, `undertakers`, `Cage Warden`, slaver and raid-retreat packages; 138 in the cannibal packages, `Hospital`, `undertakers`, `slave worker day guard`. Disposals (**Verified**, base-game survey of the built town buildings, 2026-11-16): placed Cooking Pits in the cannibal villages and capital, Corpse Furnaces in Mongrel (8), the Skinhouses, Rebirth, Okran's Shield, Black Scratch, Sho-Battai, Reaver Camps; interior Skeleton Shredders in the labs (Suspicious Lab, Island Lab, Reprogramming Workshop, Narko's Trap, Tower of Abuse); none in Heft; a cannibal nest lays one Cooking Pit at each of its three centres (`debris building`, `num centrepoints`, **Verified** data). Meitou: `TownDutySystem` (NPCs), ranked with the cage and throw-out goals; the nests' disposals are in its list too (`CorpseDisposal.Machines`) |
| goals 224 / 274 Intruder out / Throwing out | desire `FUN_1405a13a0` (**Verified**: both rows' registration stub `LAB_140037326` is a lone `jmp` to it, read in the exe's disassembly): 0 unless the character carries (`+0x348`) a resolvable character; 0 when it regards it as friendly (vfunc `0x3f0`); else 2.0 (`DAT_141682ad0`). No town, animal or death test, so a carried animal (cage desire 0) is thrown out. 274 has no effect, so its score is not multiplied by a finder (`FUN_14060fd80`). Meitou: `TownDutySystem.ThrowOutDesire`, the goals' desire in the one chooser (`TownGoals`) |
| goal 211 Freeing prisoner | finder `FUN_1408cf3c0` (`BuildingFinder_Cages`): an occupied usable cage whose occupant's sentence is served (`FUN_1405c9f00`); the target is the occupant ([locks](locks.md#wardens-goals)) |
| goal 276 Liberating prisoners | finder `FUN_1408cf140` (`BuildingFinder_CagesToLiberate`, **Verified** by decompile): the list is built by `FUN_1409fc450` with the character's status town (`+0x88`; a player outpost or a nest too) and mask 0x100: for each zone of the zone manager's loaded-zone map (`+0x168128`) within one cell of the character's zone (`FUN_1409b2d90`, 4608 units), `FUN_1409fb880` takes that zone's buildings of key 8 (cage) whose town (`FUN_1400f6c20`: the root object's handle, else the nearest town) is the status town, every one when it has none; the finder's slot 0 (`FUN_1408db880`) keeps a cage (function 8) whose faction fails the relation test `FUN_1406b2630` (own faction or relation 50 and up: allied) holding a resolvable occupant that the character does not regard as an enemy (vfunc `0x3e8`), that its squad's long-term tags do not mark hated (`FUN_1405995d0`, & 0x2b0) and whose cage is not in its path-impossible map (`FUN_1405b0290`). The finder then returns the **first** listed cage whose occupant (a character, or a hand of type 0x5b) is not of the faction `FUN_140621390` gives (the town the squad occupies, Ownerships `+0x80`, when it is set, is not its home `+0x30` and its faction is not the Ownerships' `+0x70`; else none) and that no squad mate works (`FUN_1402690e0`), the occupant its target and 1.0 its factor; none, 0. No distance test, no lock test. Order: the zones in the loaded-zone map's node-chain order, each zone's cages in its `set<Building*, less>` (pointer order; the allocator type names it), neither of which Meitou can reproduce. Data (**Verified**: a text dump of the base game's records searched for the AI_TASK `liberate captives` (enum 276), the lists read again with `meitou-tools record`): only AI packages list it: the Leader lists of `Military Assault Town`, `passing town assault only`, `Assault Town and loot food` and `Patrol map (short range) antislave` (also its Squad list), the Squad lists of `hostile occupy town` and `campaign victory occupy town`; no race or faction. Meitou: `CaptiveSystem.LiberateTarget`, looked for NPC minds by their package role (a player-faction mind only through a package role or its master's Slave list): the registered cage fixtures within one zone cell, filtered by `CaptiveSystem.CageTown`, the first that passes the faction (a cage of no faction passes: `FUN_1406b2630` returns 0 for none), path-impossible (the worker's ignore list, its lost walks to the cage), enemy, hate and squad-work tests (`Liberable`, the job's start the same squad-only claim; no occupied-town test) in the registry's order, which is Meitou's (**engine choice**): towns as they register, the player's buildings as built or as a save lists them |
| goal 42 "Getting a weapon" / 8 FIND_WEAPON / 6, 264 equip (**Verified**, decompile) | 42: B 38 hasOneWorkingArm, 4 hasWeapon (both required true in the registration `FUN_140319a60`: `FUN_14060e940(row, 0x26, 1)` and `(row, 4, 1)`, as `TaskDataTable`), desire 2.0 (`FUN_140641610` = `DAT_141682ad0`) (`AI::scoreDontWantToBeUnarmed`); plans 8 (finder `AI::findWeapon` `FUN_14099b1d0`, effect 3, acted out by row 3 "Collecting item"; row 8's desire is AI slot 19, 1.0, and the finder's factor 1.0, `DAT_14167c308`, with a find, else 0; 42's row neither acts nor has an effect, so with a weapon the scorer drops it, `FUN_14050df10`). Finder, first pass with a match, each within 100: nearest free WEAPON world item it has room for (in a town only one in its location owned by nobody or an enemy); else the first sensed dead body with a weapon (not carried, not an animal, no squad mate on it); else the first KO/crawling non-ally, player-side only with Bandits loot, not loved. `Task_EquipBestWeapon` (finishes on its first update): sections `back` then `hip`, first item whose ranged flag matches (1 for 264) and usable; an NPC whose faction is not a player faction (`FUN_1405c6a40`->`+0x250` null; **Verified**, `FUN_140346c30`) also the first WEAPON of the whole inventory (every section) in inventory order with the matching ranged flag; otherwise it equips nothing, which the handler below takes as the person's fists (state 5). Meitou: a person's 6 or 264 that draws nothing sets `CharacterCold.FistsDrawn` (states 5 and 157; any write of the drawn weapon clears it). The item goes to Character vfunc `0x3d8`: `CharacterHuman` `FUN_1405dbf80` sets the held-weapon pointer (`+0x6d8`) to it, sets item byte `+0x129`  and passes it to the fighting component `FUN_140897f30` (**Observed**: reads the held weapon for the attack stats; no inventory move seen). `CharacterAnimal`'s slot is `FUN_1405e58d0` (copies `+0x6d0` to `+0x708`). Meitou (`AiSystem.DrawFromInventory`): the hand weapon is derived from the back and hip sections (`Fighter.Weapon`), with no held-item pointer, so the item drawn from elsewhere in the inventory (WEAPON for 6, CROSSBOW for 264, the worn backpack's contents after the items; the usable test counts as true) is seated in the first weapon section it fits and the fighter rebuilt; with both sections full the hand stays empty. Player-faction characters never draw from the inventory. Data: 42 in 19 packages |
| goals 202 Escaping / 256 desire (**Verified**, decompile) | 202: desire 2.0, B !134 isChained, !79 imprisoned, restricted, no finder or acts: its work is the providers, 219 Removing Shackles (A !134, B !114 from 201 / 185 / 186) and the cage rows; never done (list A `none`). 256 desire 1 while imprisoned, not chained, in a building with a lock that is not locked. Rows' desires (**Verified**, the registration's stubs): 219 2.0, 185, 285 and 207 1.0, 133 0.5, 201 and 76 0.1 (one stub `LAB_1400280ec`); 76 and 285 are in the imprisoned and chained repertoires (category 0x55); 54 of a character target is its cage's lock (`FUN_1405a00c0`). Data: 202 in the "Escaping slave" packages, 207 in those and "Escape prison and attack target", 256 in "captured NPC" (the unload split's), 133 in none; no campaign package names them. Meitou: `EscapeGoals` |
| goal 212 Confiscating goods (**Verified**, decompile) | desire 1, finder `AI::findPrisonerWithContraband` `FUN_1408cf6a0`: cages of the current town (`BuildingFinder_Cages` (1, 0x100)) in list order, an occupant no squad mate works on, first with a stolen equipped armour piece it has room for, else any stolen item: the first cage wins. Effect 3, acted out by row 3 (`Task_Loot_AI`), whose law-enforcement branch takes one unit of each stolen item ([confiscation](carry-loot.md#33-npc-looting)) |
| goals 131 Looting food / 243 Getting food (**Verified**, decompile) | finder `AI::findSomethingToLootFoodFrom` `FUN_1408cb650` over the blackboard's target town, else the current one, else the zone grid: buildings with a non-empty inventory, owned by the looter's faction or the looter not the player's, not inside another building for an animal, not path-impossible, not a shop of the looter's faction; without function stuff when it holds food the looter may eat, with function stuff when (another owner or no production building) and it holds function-3 food (an animal also 15). Nearest wins. The blackboard's target town is the field `+0xf0` (saved as `target town`, `FUN_14026c2d0`); Meitou reads its `Blackboard.Destination` for it (**Observed**: the only other town hand written, `currenttown` `+0x138`, is the current town), else the member's [status town](carry-loot.md#the-status-town) (`TownDutySystem.TownOf`), else the 3 x 3 zone cells round it; a player storage belongs to its root building's outpost, and the run walks to the storage's operator spot (`ProductionSystem.MachineGoal`). Neither needs an own town (243's desire, AI slot 26, passes through to slot 24; the finder has no town-membership test, so an NPC looter accepts any owner's building in the area). 131: effect 68 by 284 `Task_EmptyMachine` (moves output items while there is room; nothing for a building without function stuff); 243: effect 149 by 244 `Task_grabOneFood`, whose list B needs state 82 (room) and not 12 (an ally fighting), so a full inventory starts no run (**Observed** in the original 1.0.68, 2026-11-18, one save with its control: a player character at hunger 2.3 (230 on the panel), stomach empty, no bag and no grid cell for either of the store's foods never took Getting food in 69 game minutes and put nothing down; with one 3 x 3 item dropped it took Getting food within 6 game minutes). Meitou: a player-side run tests it on the item the take picks (`TownDutySystem.TakeFits`) |
| goal 184 Ditching loot / "Put loot in storage" (finder `FUN_14059b040`, registration **Verified**; the readings below **Observed**) | Listed by 11 packages of the base data (Cage Warden, Storage Guard, Slaver Storage Guard, the law-enforcement add-ons, slave catching, ...). List A `!121`, desire AI slot 47 `FUN_1406415d0` = 2.0 (`DAT_141682ad0`, **Verified** by the stub's bytes), effect `!62` (row 93 Filling machine puts into the target). Finder: none unless the character carries a state-121 item and has a current town (status `+0x88`). Candidates are storage buildings, functions 2 BF_RESOURCE_STORAGE and 13 BF_GENERAL_STORAGE (the nearest-allies finder's mask `0x2004`; the town lists `0xd` and `2`), kept when the building's slot `0x4a0` takes one of the stolen items' records (each candidate through its vfunc `0x300`, the `UseableStuff` self-cast, **Verified**): a function 2 `StorageBuilding` (`FUN_1402988c0`) when the record's type equals its `itemtype limit` and, with a `limit inventory` list, the item is in it; a function 13 one is a plain `UseableStuff` (`FUN_140296ee0`) whose inventory takes it when a section accepts it and has room (`FUN_14074afa0`, `FUN_14074ad80`: type 7 "any" unless the limit is WEAPON, as the player's hand, [storage](buildings-production.md)), so a Secure Wooden Chest (ITEM) takes stolen armour (**Verified**, decompile; Meitou `TownDutySystem.TakesLoot`, `MachineData.TakesLoot`; #1713). A character with a home building (Ownerships `+0x38`) standing in a town of type 2 reads that building's furniture of the two functions (`Building::findAllFurnitureWithFunction` `FUN_1408ca520`) with no owner test; any other reads the current town through `BuildingFinderNearestAllies`, whose building test `FUN_1408ca5d0` passes the looker's own faction's buildings alone: its second test, `canIUseThisBuilding` (`FUN_140621230`), needs the finder's Ownerships (`+0x30`), which this finder leaves null. So neither the town's nor anybody else's storage takes the loot of a slaver passing through (**Verified**, disassembly; #4836). Nearest by squared 3D distance wins, within the orders-movement bound (`AI+0x2bc`: 2 ROAM_FAR 4.246733e7, **Verified** `DAT_1416efdcc`; 1 STAY_CLOSE `(meiDistance + 200 + tolerance)^2`; 0 HOLD_GROUND `(meiDistance + 40 + tolerance)^2`; else `1000^2`). Factor 1 with a target, else 0. Row 93 `Task_FillMachine` (`FUN_140344510`, **Verified**) puts the carried items into a storage target (see [Ditching](#ditching)). What 121, the finder and the fill of a function 13 store (`FUN_140340da0`) count is one list (`FUN_140748bc0`, **Verified**): the stolen items of the inventory with those worn (`hip`, `back` and the armour sections), then the worn backpack's, so a captive's sword that went onto the slaver's own back is stored too (#3578). A second backpack in the main grid goes in whole with what it holds; the worn one stays on (**Verified**). The fill of a function 2 store (`FUN_140343780`, **Verified**) takes the items of its type whose worn flag (`+0x129`, set by the character's equip, cleared by its unequip) is clear, and into a store of weapons (`itemtype limit` 2: Weapon Cabinet, Weapon Stand) also the one in the `back` section, stolen or not (`FUN_140747e00`, read at one cell of the section, column 5 of the first row). Meitou puts only a stolen one in (engine choice) |
| 133 / 207, 256 `Task_GetOutOfCage` | constructor flag "escape" 0 for 133, 1 for 207 and 256 ([locks](locks.md#cages-and-beds)) |

## Prisoner fate and slave rows

**Observed** (TaskData registrations in `FUN_140319a60`: desire at `+0x108`, finder at `+0x160`; the desire thunks resolve to `AI` vtable slots; task classes from their vtables).
Meitou: [simulation, captives](../simulation.md#captives).

| Goal | Desire | Finder / rule |
| --- | --- | --- |
| 135 Kill random prisoner, 282 Dinner time | AI slot 20 `FUN_14032e9b0` (**Verified**): 0 with no town in the status (`+0x88`); otherwise the town's timer entry is created first when absent (before any cage or weapon test), then 1 when the town's kill timer has passed, or every cage it knows is held by a live character (`FUN_1405a1ab0`, the CAGES_ARE_ALL_FULL test; false with no cage: it gathers every function-8 building (`FUN_1408cbea0` mask 0x100, `FUN_140a00690`) within 1.1 x the status town's radius, else of its faction's nearest town in range (nest markers left out), else every one, plus the town of the building the character stands on (Character vfunc `0x330`, KenshiLib `isStandingOnBuilding`), keeps those `canIUseThisBuilding` passes for the character's ownerships (`FUN_140621230`), and is false for no cage, an empty cage or a dead occupant, else true; **Verified**; Meitou `CaptiveSystem.CagesFull` over `FixtureRegistry.CagesInReach`, the cages the killer chooses from, whose second town is the squad's home); else 0. 135 has no list A or B and its desire no weapon test: the weapon is 134 Kill prisoner's B list (`hasWeaponEquipped`), a plan step the equip row 6 (`Task_EquipBestWeapon`, `FUN_140346c30`: back, hip, then for a non-player any WEAPON item of the inventory, else the fists, state 5) satisfies, so an unarmed captor plans an equip first and kills with its fists (**Verified**: `Task_KillPrisoner`'s update `FUN_1403534b0` reads no held weapon; its blow is the fighting component's attack `FUN_1408868b0`). Meitou: `CaptiveSystem.DrawWeapon` draws the fists (`CharacterCold.FistsDrawn`) and refuses the kill's start only where row 6 cannot run (`!139`, 38; an animal). A town not yet in the timer map gets now + uniform[1, 15) h (`FUN_14034a810`, `FUN_1409b1c80(1, 15)`), a global map keyed by the town | `FUN_1408d0d90` (also 139; one memory shared by 135, 139, 282 and the eat goals, the AI memory hand `+0x88`, **Verified**): a remembered cage whose building still has an occupant (dead or alive) is returned at once with the plain factor, with no weighting, no robot test and no event 10; if it has lost its occupant the memory is cleared and the search runs; a fresh choice is written to the memory before the robot test (so a robot's cage, once chosen, is returned by the next ask without the test). Every Character has a dialogue state (`+0x280`; other call sites use it unchecked), so the `!= 0` test before event 10 never fails. Meitou: `AiMind.FateCage`, `CaptiveSystem.FateTarget` (engine choice: a dead occupant counts as none). Search: the cage finder `FUN_1408d0770(ai, occupied, 8)`: function-8 buildings, weight clamp(1 - d^2/4608^2, 1e-5, 1), x100 same faction (another faction's only when `canIUseThisBuilding`, `FUN_140621230`, passes: [locks](locks.md#beds)), x100 in the character's home, x1e-5 for a law enforcer when the cage's parent building is not public; the best weight wins (a robot's cage competes: the finder has no robot test, only the wrapper's test below on the winner; Meitou `CaptiveSystem.FateTarget`). Its candidates are the economy 11.7 gatherer's: the status town (the same `+0x88` the kill rate reads), else the faction's nearest within 3953, the buildings within 1.1 x its radius, plus the home's town ([economy](economy.md#117-arrest), **Verified** `FUN_1408cbea0`, `FUN_140a00690`). No target when the occupant's RACE `robot` (`+0x7c`) is set; else the occupant fires event 10 MARKED_FOR_DEATH at the chooser |
| 139 Eat random prisoner | slot 19 (1) | as 135 |
| 183 Watching slaves | slot 61 `FUN_140597b20` (body **Verified**; the three rows' slot **Observed**): with a target (handle type not 0xb), slot 59 `FUN_14059e1a0`; with none, 1 while the worker does not carry (`+0x348`) and its posture (vfunc `0x368`, Character `+0xe0`) is 0, else 0. The target read is the candidate's `+0x10` (`FUN_14060fd80` passes it, **Verified**), which scoring does not reset ([commitment](#desire-and-commitment)) | `FUN_1408cd630` (**Verified**): none while itself held; first the worker's sensed list with include mask 0x60 (sense-tag bits 5 / 6, slave state 1 / 2) and exclude 0x110 (bit 4 dead, set by the sense update for a looker not of the player's faction), the first entry in slave state whose `FUN_1408ca3d0` holds is the target at once (no distance, floor or cage; a free or escaped slave in the open, or a caged one in sight: the exclude mask leaves the prisoner bit 9 in and drops bit 8, which `FUN_1408593d0` sets for a looker not of the player's faction on an entry neither seen nor heard this update, so only a slave sensed now counts; no give-up list is read, so a slave whose walk was lost is taken again, as 142's leader: the plan step's lost walk marks the task's target, the slave, and the second pass tests the cage (**Verified**, `FUN_1408cd630`, `FUN_14050d970`, `FUN_1408db510`); Meitou: `CaptiveSystem.FreeSlaveToProcess`, free or caged, not one in a bed: engine choice); else `BuildingFinder_SlavesToProcess` over its home town: occupied function-8 cages of non-player factions passing the `BuildingFinder_Cages` tests, occupant not of its own squad and needing processing, the cage on the watcher's floor (vfunc `0x60`, `+0xa4`) and in the same building (the `isIndoors` handles, vfunc `0x1d8`, compare equal; two outdoor parties are equal) and within 3D squared distance 32400 (`DAT_1416e18fc`) of it (**Verified**, `FUN_1408cd630`) |
| 260 Watching for new slaves | slot 61 | `FUN_1408cc110`: the same building finder; the first occupant that is not down (vfunc 6) and in slave state 0 |
| 167 Capturing slave | slot 61 (as 183) | `FUN_1408cdd00` (**Verified**; the 0xa7 registration in `FUN_140319a60` stores `LAB_140025f2c` at TaskData `+0x160`, a `jmp` to it in the 1.0.68 exe; 0xa8's `LAB_140003c9c` jumps to `FUN_1408cdf50`): the capturer's own sense entries (`FUN_140853960` over the AI's map, no squad sharing, no distance cap: `DAT_14169bc38` is the largest float; nearest by 3D squared distance to the target's current position, vfunc `0x40`), so the building rule is the sight test's ([perception](perception.md#sight)): a downed target is never heard (not moving, not in combat mode), so one in another building is a candidate only when either stands on top, or while an entry from before lasts ([decay](perception.md#senses)); tagged KO or CRAWLING (0x4008; CRAWLING = posture 1 or 2 out of combat mode, or in a bed) and not ally or dead (0x11), counted down when unconscious or posture > 0; uncarried, free, not animals, not worked by a squad mate (`FUN_1402690e0`; no give-up list is read, **Verified**), NPC class (status `+0xdc`) not 1 LAW_ENFORCEMENT, 3 TRADER or 5 DIPLOMAT, slave state not 1, not maimed (`FUN_140644170`: a leg stump, or both arms stumps); the nearest. The 168 carry finder (`FUN_1408cdf50`) uses the same down test but refuses posture 1 (staying low). Meitou: `CaptiveSystem.NearestDown` (the entries the mask keeps, 0x11 or 168's 0x210 as ally / imprisoned tags, then characters within sight the capped block lacks that pass `CharacterFacts.Perceives`; the KO / CRAWLING tags are not tested, Meitou has no CRAWLING bit, the target's current state is: engine choice), `Down`/`Maimed`, no test of shackles either: an escaped slave (state 2) still wearing them is cuffed again, as the plan follows a goal's effect whether or not it already holds ([planner](#planner)) and row 166's list A has `!124` isTargetEscapee (#3576). **Observed** (headless, #314 save, Sho-Battai): Slaver Shop members in their Longhouse do not pick the KO'd raiders in the Police Station; one inside it picks those beside it, not a KO'd character 1600 away outdoors. Plan and tasks: [Slave work, shout and capture](#slave-work-shout-and-capture) |
| 168 Carrying slaves | `FUN_140599480` (the rescue desire) | `FUN_1408cdf50`: sensed (0x20 / 0x210, bit 5 = slave state 1) down characters in slave state, owned by its faction (status `+0xe0`), uncarried, free; the nearest. Row 170 (lift and heal first) lists !78 not imprisoned, !22 needs first aid (evaluator not decoded: a thunk), 80, 27, !26, isAtLocation and the planner reaches it for the victim, running a first aid row (25) first for a wounded one. Meitou: the planner plans it (`CaptiveGoals`); the start refuses a carrier `CarrySystem.CanCarry` rejects; a slave up again before the lift ends the job ([captives](../simulation.md#captives)). | **State 22 `needsFirstAid`** (`FUN_14099d8f0`, **Verified**): the target (a character, or a squad's) is not a robot (a byte of its race object) and its organic first aid need (`scoreFirstAidNeed`) is above 0.01 (`DAT_141682ad8`); a plan for 168 thus runs row 25 First aid (kit 23, arm 38) on a hurt victim before the lift, and fails without a kit. Meitou: the job at the slave treats first (`FirstAidSystem.NeedsFirstAid`, `TreatBeforeLift`: a kit and an arm, else the job is given up).
| 173 Gathering slaves, 245 Gathering unholy slaves | slot 63 `FUN_14059b940`: 1 while the platoon's slave list holds at most 3 characters up and free (vfunc 6 false, `+0x2f8` 0) | 173 `FUN_1408cc4b0`: the nearest occupied processable cage of its faction in the 3x3 zone cells (4608 units, `FUN_1409b2d90`) round the gatherer, filtered by the town the character stands in (`status +0x88`) or unfiltered when it stands in none (**Verified**, `FUN_1409fc450` / `FUN_1409fb880`: town argument null passes all). Each candidate (`FUN_1408db510`): a cage (function 8) with an occupant (`UseableStuff` vfunc `0x4f0` false), not the player's, usable (`FUN_140621230`), not in the gatherer's give-up list (`FUN_1405b0290`), and worked by at most `+0x3c` squad mates (`FUN_1402690e0`), which 173 sets to 0x100: no claim in effect, so gatherers of different squads head for the same cage and the first lifts it (**Verified**; Meitou `CaptiveSystem.GatherCage` takes no claim for 173); 245 `FUN_1408d1410`: own-faction cages, the first occupant that is a woman (appearance `sex female`, `FUN_140295a50`) or of another race than the gatherer, **Verified** (no distance sort; the occupant is never tested for being a player character, down or busy) |
| 217 Gathering slaves for shipping | slot 64 `FUN_140597b80` (**Verified**): 1 in a TOWN or OUTPOST (town `+0xd8` 2 or 1); when the town's owner faction is the player's (`+0x250` set) or anti-slavery (byte `+8`, `anti slavery`), only if the worker's faction is its ally (`FUN_1406b2630`; the same faction counts), else 0 | `FUN_1408cc600` (**Verified**): `BuildingFinder_Cages` (`FUN_1408db510`) over the blackboard's town, cages the worker may use that are occupied (`UseableStuff` vfunc `0x4f0` false), not on its give-up list (as 173's) and that no other member of the squad works (`FUN_1402690e0` at most 0, the finder's `+0x3c`); then, for a cage whose owner is not the player's, dropped when the occupant is missing (a player occupant is not: the occupant's player flag is never read, **Verified**), down (vfunc `0x30`: KO, dead, carried, ragdolled, posture 3 or more) or crippled (vfunc `0x360`, byte `+0x5b8`, [combat](combat.md#crippled-flag); Meitou `CombatSystem.IsCrippled`), or when two squad mates already work the occupant (`FUN_1402690e0` at least 2: `Blackboard::howManyGuysWorkingOnThisSubTarget`, the blackboard entries whose worker is neither the asker nor the target and whose sub-target is the target; not the give-up list); the nearest |
| 174 Ordering slaves (`Task_GetSlave`) | slot 19 | its start (`FUN_14035a7a0`, **Verified** through vtable slot 1) posts world event kind 5 (target, self) to the GameWorld list `DAT_1421346d8` and calls the release task start `FUN_1403570a0`. The world update replays kind 5 as `setChainedMode` (see [capture](#slave-work-shout-and-capture); effect: 116 TARGET_IS_MY_SLAVE). Row 174 needs 134 isChained, supplied by 166 Restraining when needed |
| 182 Processing slave (`Task_ProcessNewSlave`) | slot 19 | 3 s of `medic`; then every item of the whole inventory whose record type is WEAPON (2), then ARMOUR (3), ITEM (4), CONTAINER (46) (`FUN_1407469c0`, **Verified**), not locked (vfunc `0x2f0`), not ARMOUR with `stigma` 6 (+0x244, slave garments) and, in the ARMOUR pass (`FUN_140343480`, handed the worker faction's `slave clothing`), none of that list (**Verified**; so a slave processed again with unlocked shackles keeps its kit and is not dressed anew, #356), goes to the processor's worn backpack (`FUN_1405cb320`), else its inventory (`Inventory::addItem`, slot 2 `FUN_140745c80`, with the drop flag: what neither takes is dropped at the processor, unit by unit through slot 7; the add, slot 3 `FUN_14074bd20`, tries the sections that are not type 7 first, **Verified**)., each marked stolen from the captive on the way (`Item::notifyTheftFrom`, slot 106: an item with no owner yet, **Verified**), so a processor whose package lists 184 Ditching loot (Cage Warden, Slaver Storage Guard) carries the kit to a storage (#977, **Observed**) (the WEAPON and ITEM passes are skipped when the processor's faction has byte +0x30 set); only when the captive's `legs` section is empty is the faction's `slave clothing` made and put on, each template its section does not already hold (`FUN_1403560e0`); event 35 INTRODUCING_NEW_SLAVE (37 RECAPTURED_A_SLAVE when vfunc `0x3e0`) to it; slave state 1 (`FUN_1405a4940`), the owner setter `FUN_14032e430` (leaves the old owner's list, writes the new owner's faction to status `+0xe0`, joins its list) called **only when the owner handle `+0x328` resolves to nothing**, so a live owner and its faction stay (**Verified**, `FUN_14035aa20`); then the captive's `OrdersReceiver` is reset: `FUN_140507530` (the `+0x10` hand, the second list `+0x70`, the current goal) and `FUN_140507280` (perma-jobs `+0x88`) destroy every entry; the order queue stays (**Verified**), and job 187 Obedient Slave is added toward the owner; at the end `FUN_14067aca0` clears the captive's TEMP_ENEMY, criminal and aggressor short-term tags in the memory of the processor's squad, its sensed allies' squads and every platoon of its faction (it adds nothing to a slave list, **Verified**; Meitou: `CaptiveSystem.ForgiveCaptive`, allied characters within sight stand in for the sensed allies; the sensor's ENEMY bit and the town list are not modelled) |
| 188 Working the slaves | slot 65 `FUN_14059a0a0`: 0.25 x the platoon's slave list size | `FUN_1408cd940`: a random live, uncarried, free slave of the platoon's list that no squad mate works (`FUN_1402690e0`; no give-up list is read, **Verified**); B list isDialogDelivered; the event is the row's own, 38 SHOUT_AT_SLAVE_WORKER (**Verified**: the registration stores 0x26 at TaskData `+0x130`) |
| 192 Delivering slaves | slot 65 `FUN_14059a0a0` (**Verified**): 0.25 (`DAT_141696c80`) x the entries of the platoon's slave list, 0 with none; the same slot serves 188 and 194, 218 uses 66 | none; TaskData flags 0 (it neither acts nor has an effect, **Verified**), so once in the town its plan is its own row alone and the scorer drops it; B: !26, atDestinationTown. State 26 `FUN_140599e90` (**Verified**) is false for a crippled character, true for posture 1 to 3, in a bed, or two flags; so the leader hands nothing over while it crouches or lies. 53 brings it to the town (the only provider of state 36, [town goals](#town-goals)). Meitou: `CaptiveSystem.DeliverDesire`, `StepDeliver` |
| 194 / 218 Selling slaves | 65 (194 shares 188's stub `LAB_14003a918` and so its desire, 0.25 x the platoon's slave list; 218's stub `LAB_14005096b` is a different one, **Verified**); 218 slot 66 `FUN_140597c70`: only in a prison or slave camp (town type 7, 5) | `FUN_1408ca950`: a random (`FUN_1409fb020`) building of function mask 0x80000 and designation 10 (slave pen) in the 3x3 zone cells round the leader, of its faction or one it may use (`FUN_1408ca5d0`), in the town the leader stands in (status `+0x88`), a target already held kept (**Verified**), whose owner is a character or squad (`+0xd8` 1 / 0x22): its leader; B isDialogDelivered (event 39 SLAVE_DELIVERY) |
| 172 Getting in my cage | slot 19 | `FUN_1408caaf0`: for a character whose owner handle is a character or squad, whatever its slave state (no state test, so an escaped slave that keeps its owner finds one too; **Verified**, decompile; Meitou: not state 0): the nearest free cage of the owner's faction (**Verified**: `BuildingFinder_Cages` over `FUN_1409fc450` with town argument 0, so no town filter, in the 3x3 zone cells round the slave; no squad mate may be on the cage) |
| 189 / 190 Worker | slot 19 | `FUN_1408cac60` / `FUN_1408cadb0`: a random building of the platoon's town whose BuildingFunction is in mask 0x41a (bits MINE, RESEARCH, REFINERY, CRAFTING); a character whose side differs from the town's (squad ownership `+0x250`) only works there as a slave of state 1; none found: 0 (Meitou: `AiSystem.WorkAllowed`, used by the desire and the pick). Effects IS_WORKING (123, 189) and IS_WORKING_PRETEND (136, 190), acted out by 87 / 221 Operating machine |
| 187 Obedient Slave | - | no desire or finder: a job added when a character is enslaved (the slave window's sale, processing), scored by its own branch in `FUN_14050e5b0` (see below) |
| 230 Eat corpse (**Verified**) | slot 19 (1) | `AI::findCorpse_onGround` `FUN_1408cfde0`: sensed DEAD, lying (ragdoll or carried), race `carriable`; an animal eater: not a robot, not its own race; not carried, no squad mate on it; nearest. Effect 135 TARGET_IS_EATEN is always false (`AI::noneState`), so it always plans 220 on the target and stays chosen while the finder finds it |
| 233 Eat body (**Verified**) | slot 19 (1) | `AI::findDeadOrKOBody_onGround` `FUN_1408ce680`: sensed KO, DEAD or CRAWLING, not ALLY, not a robot, not the eater's race, lying or unconscious or dead, not carried, no squad mate on it; nearest (a KO victim is eaten alive) |
| 232 Find crops (**Verified**) | slot 19 (1) | `FUN_1408cb810`: in the blackboard's target town, else the current one, whose faction does not coexist with the eater's (`FUN_1406b23c0`): a current farm target kept, else a random farm (class 13) with grown > 0.4 and died < 0.9. Effect 144 "am hungry" is always true, so it always plans 231 `Task_EatingCrops`: each update `eat` clip, crime 14 on the eater against the farm's faction, `FarmBuilding::eat(age 1 x dt)`: an accumulator past 1 destroys the next plant (growth -10, the harvest index), one plant per game second. Data: 230 in 5 packages and 7 races' `AI Goals`, 233 in Beak Thing and the spiders, 232 in the river and swamp raptors |
| 237 / 236 Worshiping (**Verified**) | slot 19 (1) | `AI::findFogmanWorshipTarget` `FUN_1408ce880`: a remembered cage with an occupant kept; else in the nearest town the first cage whose occupant is being eaten. Effect 146 is always false, so 236 `Task_WorshipTarget` runs on it: beyond 60 walk to the cage, within stop, face it, `bowing`, every uniform[3, 14) game s event 53 (no target); no end of its own. Data: 237 in the fog packages |
| 277 / 278 / 279 dog limb play (**Verified**) | 277 1; 278 `AI::scoreDogPlaying` (mouthful: 0.3 a player squad's dog over 0.4, else 1.1; a player adult over 0.95: 0); 279 `AI::scoreDogPlayingChase` (1.2 NPC; player: 0 adult, 0.3 over 0.2, 0.6 younger) | 277 `AI::findLimbOnGround`: nearest limb (function 17) within 200 in its location (an adult not while fed or hunger above 2.75; returns 1 even with no target). 278 `Task_DogLimbRunningPlay`: first run 80-180 past the centroid of who it senses, away; then random legs of 1000-1400, a new one under 200 left, speed 999; ends when the mouth empties. 279 `AI::findAllyAnimalWithFoodInMouth`: first sensed awake ALLY animal with a mouthful, followed. State 149: a mouthful or food in the inventory or backpack. Data: Bonedog and Boneyard Wolf race `AI Goals` |

- **State evaluators** of these rows (**Verified**: each id's registry thunk followed to its function in the 1.0.68 exe): 98 `MACHINE_OCCUPANT_IS_ALIVE`
  `FUN_1405a1940` not dead (`+0x5bc`); 142 `isTargetRestrainedOrKO` `FUN_1405a17a0` dead, down (vfunc `0x30`) or held in something (`+0x2f8` not 0); 134 `isChained`
  `FUN_1405a1db0` the chained byte `+0x320` (`setChainedMode` sets it; Meitou: locked shackles worn); 124 `isTargetEscapee` `FUN_1405a2080` slave state not 1
  (`FUN_1405c8aa0`, the status's first int, which `FUN_1405a4940` writes); 116 `TARGET_IS_MY_SLAVE` `FUN_1405a2170` chained and the asker on its owner list; 118
  `FUN_1405a2290` unarmed; 120 `FUN_1405a6f60` looks like a slave (`FUN_1405a6bb0`); 115 `IS_CARRYING_TARGET_HEALTHY` `FUN_14059ab30` carrying the target (48) and
  not `needsFirstAid`; 143 `farm has food` `FUN_1408ca350` a farm (function 13) grown past and died below the thresholds; 155 `iHaveSomeSlaves` `FUN_14059a0e0` the
  platoon's slave list not empty; 149 `gotAFoodItem` `FUN_140597e20` a mouthful, or food (item types 0xf, 3, excluding a living character's death items; Meitou
  `FeedSystem.HoldsFood` also checks race edibility) in the inventory or backpack; 144 always true; 135 and 146 always false.
- **Kill** (`Task_KillPrisoner`, 134 and 196): faces the target (a character, or a cage's occupant) and plays `chop down static`; each time the clip passes 0.55 the
  character's weapon attack (`FUN_1408868b0`, the race multipliers included) lands through the target's take-hit virtual and the target says event 11 SCREAMING_TORTURE. When the
  target is dead the character's town gets a new kill time, now + uniform[1, 15) h. 134 needs a drawn weapon.
- **Eat** (`Task_EatPrisoner`, 220): walks to within 20 of the target (XZ); a robot target ends it. A target not in a cage (`+0x2f8` ≠ 2) that is getting up (`+0x278`) takes one bite and the eater is ordered 35 Running away from it (clear; **Verified**, `FUN_140353c50`). The walk is not this update: row 220's list B holds state 1 (at the target), so the plan walks there first as row 1 Moving and the 35 comes only once it eats (**Verified**, row 220 and `FUN_140353c50`; Meitou's walk is the same). Otherwise each update: faces it, plays `eat`, says event 52 EATING_SOMETHING_SOUNDS,
  and calls the target's being-eaten virtual with 1.0 (`FUN_1404356f0`; every bite, first thing, the medical update `FUN_140650370` writes -1 into the KO timer `+0xa0` and sets Character `+0xec` `playerWantsMeToGetUp`, **Verified** decompile: a knocked-out victim wakes at the next medical update unless a vital part, the blood or a hunger knock-out holds it down, and one playing dead gets up; Meitou: `MedicalState.BeingEaten` writes the timer, `CaptiveSystem.Eat` the get-up): unless dead, and while vfunc `0x358` `isLiterallyUnconciousNotPretending` is false or it is getting up (`+0x278`), the
  target says event 11 to the eater (**Verified**, `FUN_1404356f0`; so one knocked out screams at the bite that finds it getting up, which also sends the eater running; Meitou: `CaptiveSystem.Eat`) and gains toughness XP (`FUN_1408c6430(stats, dt, 10, 21)`: the continuous entry, [character-stats](character-stats.md#levelling-xp), amount 10, stat 21 Toughness), then the
  medical update `FUN_140650370`: rate = 1 x lerp(2, 0.4, toughness x stat scale x 0.01) per second (x5 instead when medical `+0x164`); parts from the last down:
  the first with h - 1.1 s > -M loses rate x dt from flesh and from the treated pool and the update ends; a limb part (arm or leg) is handled only when its limb slot reads original (`FUN_1400cd450` 0; a stump, prosthetic or crushed limb is skipped, **Verified**); a limb with nothing left to bite has its whole limb slot cut (`FUN_14064edc0`, no per-part severance flag, and with its item flag 0: no severed limb item drops, **Verified**) when the global `DAT_142133504`
  is set (Meitou: `MedicalState.BeingEaten`); with nothing left, a counter `+0x15c` rises, and past 5 the character dies ("eaten"; "{1} has been eaten alive." for the player's). A robot is never eaten; the first update with nothing left to bite, when the eaten character's faction has the player flag `+0x250`, posts a type 0xc message to the global event list `DAT_1421346d8`. The end
  of the task resets the town's kill time as Kill's does. A target not imprisoned and with `+0x278` set is bitten once and the eater re-ordered (order 0x23; Meitou: `CaptiveSystem.RunFrom`,
  the order `FleeSystem`'s).

### Slave work, shout and capture

Meitou: [simulation, captives](../simulation.md#captives).
- **Worker** (189 `AUTO_LABOURING_MINES`, 190 `..._PRETEND`; **Verified** registrations in `FUN_140319a60`: effects 0x7b IS_WORKING and 0x88 IS_WORKING_PRETEND, finders `FUN_1408cac60` /
  `FUN_1408cadb0`; only 190 commits, 0.5 + r x 2 h, crowd 1). They are not slave-only: the data lists them in "worker fighter indie resident", "Shop" (slave list), "working mines and farms",
  "Work, Protect, Capture", "South drone sacrifice farmer" and, in the Slave role list, "slave worker day guard" (171 at 0.1, 189, 172 at night, 190). The finder asks the worker's own status town
  (AI `+0x18` `+0x88`, the field 135's desire and the 173 and 276 finders read, **Verified** `FUN_1408cac60` / `FUN_1408cadb0`; the blackboard's town is `+0x138`; with none, every town's buildings in the 3x3 zone cells round it, not modelled: Meitou finds none) for a building through `BuildingFinder_SpecialFunction` (mask 0x41a read as bits, **Observed**: 1 MINE, 3 RESEARCH, 4 REFINERY, 10 CRAFTING) and takes one at random
  (slot 2 `FUN_1409fb020`: index `FUN_1409b3b40(0, n - 1)`); the town test is the one in the table above. Acting out is 87 (real: needs the machine's inputs and output room, power, a free operator slot) or
  221 (pretend); both `Task_OperateMachine` ([sitting and the held tool](ai-tasks.md#town-goals), [production](buildings-production.md#production)). So a pretending worker
  operates the building as a real one does (**Verified**: the factory fills the task alike for both rows and the update `FUN_14035bc90` reads no row: once `tryOperate` (slot `0x4f8`) passes, whatever the machine holds,
  it calls the operating XP ([seat XP](#town-goals)) and the building's work step (slot `0x4b0`), which works a fed refinery or a mine as 87 does; Rebirth's Quarry Mines and the Manual Stone Processor both have `stat used` labouring, merged data).
  At a bench the work step makes nothing for an NPC town (**Verified**): `ResearchBuilding`'s (`FUN_14029b8d0`) acts only when the owner faction has the player flag (`+0x250`), `CraftingBuilding`'s (`FUN_1402b5a40`)
  only at status 2 with a current craft. Meitou: 189 operates the town building's machine when its plan starts with 87 and empties it when it starts with 92, 190 operates it with 221 (`AiSystem.WorkAtMachine`, `ProductionSystem.TownOperate`) at its functionality's clip (`stonemine` by default, with its `animation events`, [audio](../audio.md#characters-footsteps-combat-voices) "Machine work"; [NPC town machines](buildings-production.md#npc-town-machines)); **it walks to the building's use node nearest it and has arrived within the building functionality's `use range` of that node, twice that when not moving ([work distance](buildings-production.md#work-distance)).
  - **The finder's visit** (`FUN_1408cebe0`, the query's slot 0, **Verified** by disassembly) keeps a building when all of these hold:
    - `getUseableStuff()` (vfunc 0x300) is set and `getBuildState()` (0x228) is complete;
    - its function (0x2f0) is in the mask, and it is of the query's town;
    - a test of the building against the worker passes (`FUN_14003bd0e`), or the worker is in slave state 1;
    - it is not on a list of the worker's (`+0x650`, `+0x20`), and a foliage building (`+0xc0`) is within reach;
    - `UseableStuff::couldIOperate(worker)` (vfunc 0x500, `FUN_1400f7c90`, the same for UseableStuff, ProductionBuilding and
      CraftingBuilding) holds: not `dontNeedWorkRightNow()` (0x4e8: a constant 0, `FUN_1402ab3c0`, for UseableStuff, ProductionBuilding and CraftingBuilding; ResearchBuilding's `FUN_1402995e0` is true only for a player-owned bench with no current research, FarmBuilding's for a growing crop), and the worker already
      operates it or the operators (`+0x3d0`) are fewer than `numOperatorsMax` (`+0x3ac`; the functionality's `max operators`, 6 for a
      Stone mine, 1 for Stone processing).
    - So the finder takes a refinery with a free slot whatever its inputs.
  - **The plan refuses an empty machine**: 87's B list has !62 `machineHasEmptyInputs`, whose only provider is 93 Filling machine (67
    `haveSomeResourcesFor`, from 94 and a source of the input). **Observed** (a local probe's state 0.5 hold, Rebirth, N = 1): the
    original's slaves on 189 work only the quarries (Stone mine) and never the four unfed Manual Stone Processors.
  - **A bench passes 87's list B** (**Verified**, vtables): a `ResearchBuilding` has no StorageBuilding cast (`0x2f8` `FUN_1402adb10` returns null), so `!62`, `!63` and `!89` hold there, and `!169` needs production class 6 (**Observed**: the class has no slot `0x5a8`); so 189 operates
    research benches too, power as at any machine.
  - Meitou: 189 picks only a workplace it can run (`AiSystem.RealWork`): a mine, a research bench, a crafting bench whose sections draw nothing (no queued craft binds them, `CraftingBuilding::vfunc_182`, **Observed**), or a refinery with a machine
    running there that has its inputs. An NPC town's refinery counts only once it holds its inputs: the pick does not ask whether 94 / 93 could fill it (engine choice for the plan's fill-or-fail).
    190 (pretend, no 62 in 221's B list) still picks any workplace. `Task_OperateMachine` (87 and 221) adds the worker to the building's
    operators at its start (`FUN_14035b430` -> `tryOperate` `FUN_1400f8030`) and removes it at its end (`FUN_140347350`, **Verified**), so a
    pretending worker takes a slot too, and always at the building its plan works at.
  - **A full machine** (**Verified**): `tryOperate` refuses a new operator once the operators reach `max operators`; the start then sets the failed
    flag (`+0x26d`), before it takes up the building's special tool, and the flag's handler (`FUN_14050d080`) zeroes the goal's timer and asks a
    replan. So the plan goes with the task: the next update plans afresh, and the finder leaves the full machine out (`couldIOperate`).
  - Meitou: a member on 189 or 190 holds an operator slot (`AiMind.WorkPost`, `AiSystem.ClaimWork`, serial on the package cadence, the kept slots
    reserved first; engine choice: from the claim on, not from the task's start) at the workplace its plan works at (`AiSystem.PlannedWork`): up to
    the functionality's `max operators` per workplace, no limit for a building without a functionality record. A worker whose machine refuses it
    (`ProductionSystem.TownOperate`), or whose claim finds no free slot there, fails its task as the original's does (`AiSystem.FailWork`).
- **Obedient Slave** (187, flags 0x75, TaskData kind +4 = 1 and +8 = 0 like a plain job, no lists, no desire or finder of its own, task class `Task_Blank`). Meitou:
  [simulation, captives](../simulation.md#captives). A **perma-job** (it sits in the character's job list, `+0x88`), not a goal, whoever the character is.
  - **Added and removed** (**Verified**, `FUN_1405a4940` slave state setter -> `FUN_14032e0d0`): when the slave state *changes* (the setter does nothing for the same state), a change **to 1**
    destroys the second list, the current goal and the perma-jobs (`FUN_140507530`, `FUN_140507280`; the order queue stays) and adds job 187 toward the character's owner handle (character `+0x328`, `FUN_1405086d0` with the
    permanent flag, which turns the jobs switch on); a change **to any other state** (0, 2 or 3: the setter passes "new state is 1") removes the first job of type 187 and stops, or, when the list holds none, runs the same two resets.
    So freeing, an escape (state 2) or bail ends the obedience at once. DA 28's split also destroys the perma-jobs (`FUN_1405ce4e0` -> `FUN_140507280`, **Verified**): the slave keeps state 1
    and its owner but no longer holds the job, so it plans with its own lists ([dialogue](dialogue.md) DA 28; Meitou: `CharacterCold.ObedienceLost`, which `AiSystem.ObeyedRoles` and the
    protect desire read, cleared by every state change and reset). `Character::setChainedMode` (`FUN_14032e590`, which sets state 1 first, writes the owner handle from its target and the owner's
    faction, runs the same two resets, adds the job and then puts the shackles on, **Verified**) and processing (182, `FUN_14035aa20`) do the same reset themselves, whatever the old state. The job is
    saved with the list (`pjob<i>` 187, `pjobT<i>` the owner handle).
  - **Scored** (**Verified**, `FUN_14050e5b0`, both job passes, the urgent one at step 3 and the full one at step 5; the jobs switch gates it like any job, the list of ignoring types does not hold 187):
    for a character in slave state 1 (`FUN_1405c8aa0`) that is **not sneaking** (`Character::isStealthMode` `FUN_1405c9750`) and whose owner handle (`+0x328`) names a character (type 1) or a squad (0x5b)
    that resolves to a platoon, the entry is not a candidate itself: the owner platoon's **Slave role list** (role 4, priorities 1 to 3: mask 0xe, `FUN_14026b790`) is loaded into the slave's own goal
    list (`+0x178`) and scored with the normal scorer `FUN_14050df10` (desire x finder x weight x crowd, hour window; a goal that plans runs) into the same candidate map. Their keys are the
    goals' scores (typically 0 to 2), below the first jobs' keys (N + 8, N + 7, ...). **So at step 3 the owner's Slave goals beat the character's own priority-3 goals (Self preservation, Getting food, 15 Protect allies)
    and every job but the kind-2 ones**; a slave whose list plans something never reaches them. With the gate failing (not state 1, or sneaking) the entry is scored as a plain job, whose
    desire is a default function (`LAB_1400215ee`) on a blank task: nothing is read as running. If the list plans nothing, the step goes on as for any character.
  - **What the Slave lists hold** (**Verified**, the resolved Slave lists of the AI_PACKAGE records of the merged base game, Dialogue and rebirth through `AiDatabase`, 64 entries before inheritance): 171 Following master (in 35 packages,
    priority 2), 172 Getting in my cage (23, priority 2), 41 Attack enemies of my slavemaster and 143 Protect own squad (5 and 4, priority 3), 35 Running away (the police and prison packages),
    14 Idleness (the cage wardens at weights 0.05 to 0.11), and the slave camps' workers: package "slave worker day guard" 171 at 0.1, 189 Worker 5-22 at weight 2, 190 Worker (pretend) 5-22 at 1.5, 172 at
    night (22-5) at 0.5, 14 at 0.05; "Shop" and "Shop catun" 190. Read so (**Observed**): a slave owned by a squad running that package works the town's mines by day and goes to its cage at night.
  - **The plan** (**Verified** for the targets): 171 is `Task_FollowLeader` (the same class as 141), which follows the slave **owner** if the character has one, else (no owner handle, or
    one that resolves to nothing) its own platoon's leader ([pathfinding](pathfinding.md#following); Meitou: a master squad with no living leader falls to the own squad's leader, `FollowFactor`): its target (slot 5 `FUN_14033b220`) is the formation spot (`FUN_1402703f0`) the owner's platoon's blackboard gives the character
    when the owner handle (character `+0x330`) is of type 1 or 0x22 and resolves to a platoon with a blackboard, else the spot its own platoon's gives; it copies the leader's sneaking every update, so **a slave following a master who is not sneaking cannot sneak**, and escapes by sneaking only while it stands or works.
    189 / 190 are the worker rows ([above](#slave-work-shout-and-capture)): the finder asks the slave's **own status town** (`+0x88` of its status, not its platoon's blackboard, whose town `+0x138` the AI's rule writes from the
    platoon's leader (`FUN_1402688d0`, [AI](ai.md#package-classes))); a character whose side differs from the town's works only in slave state 1. 172 is the slave's own walk into a free cage of its
    owner's faction (finder `FUN_1408caaf0`). The crowd factor of the scorer (TaskData `+0x34`) is the default 1 for every goal the Slave lists hold (**Verified**: no registration in
    `FUN_140319a60` writes it for 14, 35, 41, 143, 171, 172, 189 or 190, and AI_TASK records carry no such field), so the master squad's mates on the same goal change no score.
  - **Leaving the night cage** (**Verified**, `FUN_14026b790`, `FUN_14032ebd0`, `FUN_14050f800`, `FUN_14050fe10`, `TaskRepertoire` slot 1 `FUN_14032dbf0`): there is no own release. Getting in
    (107 `Task_UseCage`, start `FUN_140358040` -> `FUN_140330600`) locks the cage and sets the imprisoned repertoire (4; 0x10 in a cage that restrains movement). The Slave list is loaded through the
    Tasker factory with the slave's repertoire, which makes nothing for a row the repertoire lacks, and the planner looks the root row up in the same repertoire, so a row it lacks plans nothing
    (an empty result, value 0); a list loaded before the caging is kept but its 171 / 189 / 190 then plan nothing. Of the Slave goals only 172 (flags 0x55) and 14 (0x75) carry the bit; 171 (0x61),
    189 and 190 (0x1) do not, and no Slave goal needs `!79`, whose providers 133 / 207 / 256 (0x74) would in any case need the cage unlocked (`!54`). `Task_UseCage`'s end (`FUN_140348330`) only
    resets the animation. So in the morning a caged slave stands (14 in its hours) until another lets it out: its master's gatherers (173, 217, 245, [Prisoner fate](#prisoner-fate-and-slave-rows)), a
    release, the player, or the other callers that clear the hold (`FUN_140330600` with 0: a lift `FUN_1405cff90`, being bought free `FUN_1406add20`, the Building virtuals at slots 73 and 81
    `FUN_1402a2860` / `FUN_1407ad6c0`); `Task_FirstAid`'s end also takes a friendly caged patient out ([first aid](character-stats.md#first-aid-update), Letting a friend out).
  - **Other readers of "has job 187"** (`FUN_140597380`): 15 Protect allies' desire `FUN_140599b90` is **0** for a slave in state 1 holding it (**Verified**, sneaking or not); `chooseBestAttackTarget` (`FUN_14059e300`) never scores a candidate in state 1, chained with the chooser's faction its owner (`FUN_14032e2a0`), that holds it (**Verified**, [target score](combat.md#attack-slots-and-circling)); `FUN_1408569a0` spares its owner's friends ([sense tags](perception.md#sense-tags-who-is-an-enemy)).
    `FUN_140852700` (**Verified**, disassembly) holds when the target has no order queued (its order list empty, or one entry of type 65 or 52) and the AI it is called on holds job 187. Its only callers,
    the escaped-slave test `FUN_140855a80` and its helper `FUN_140852750`, are reached from the sight pass `FUN_140859680` through `FUN_140856b50` with the **looker's** AI, and that pass has
    already returned for a looker in any slave state but 0. A character in state 0 holds no job 187 (only a change to 1, chaining or processing adds it, after clearing the list; every
    change away from 1 removes it), so the test is false there and the job exempts no slave ([escaping slave spotted](#slave-work-shout-and-capture) below).
  - The status tooltip tells the player: "Your character will have a permanent job assigned called [Obedient slave]. While this is active he will automatically work for his master."
  - **Meitou**: a slave obeys through `AiSystem.ObeyedRoles` (the gate above; an NPC holds the job in effect, `CharacterCold.ObedienceLost` standing for a split,
    a **player character** holds it in its list), with the Slave list of the squad it obeys, `CharacterCold.SlaveMaster` (the owner squad of the squad factory's slaves, the slaver who bought or
    processed it, the arresting guard's squad, the receiver of a delivery), its own squad included whatever its squad role there (a guard enslaved by its own squad drops its guard goals and its
    turret, seat and sitting claims, #991). The chooser's job passes score those goals (`TierRungs.PickJobPass`) for an NPC and a player-faction mind alike, and the winner is acted out as any
    goal of theirs ([simulation](../simulation.md#captives)): **171** follows the owner, else the master squad's leader; **189 / 190** work a random workplace of the town the AI's
    worker finder reads (the worker's own status town, `AiMind.WorkTown`, `AiSystem.WorkTownAt`), holding one of its `max operators` slots (`AiMind.WorkPost`),
    189's plan making room and fetching inputs (the planner holds 89 false, [buildings](buildings-production.md#npc-town-machines)); **172** walks into the nearest free cage of the owner's faction (`CaptiveSystem.OwnCage`) and stays until let out;
    **41** / **143** are the AI's combat goals; **35** (for a player-faction slave the player-faction vetoes, `AiSystem.PlayerSideRunDesire`, [combat](combat.md#fight-lifecycle-and-orders)
    "Self-defence"); **14** stands. A faction owner with no squad has no master: nothing runs. `SlaveMaster` is saved as the master platoon's slave list: after a load it is the squad of the platoon whose list names the slave, else of the owner character the save's
    `slaver` handle names ([save](../formats/save.md)), else of the one the job's saved handle names (`CaptiveSystem.RestoreSlavers`, once that character is loaded; the escape far from the owner
    waits for either, `ObedientSlave.PendingOwnerJob`), so 41's finder and the senses read it as the original's owner handle.
- **Escaping slave spotted** (**Verified**, decompile and disassembly of `FUN_140859680`, `FUN_140856b50`, `FUN_140855a80`, `FUN_140852750`, `FUN_140852700`,
  `FUN_140853620`, `FUN_1405c8a10`, `FUN_140998790`, constants from the data dump): the sight pass of an NPC looker in slave state 0, whose faction has no player flag and no `anti slavery` (faction `+8`, the FACTION bool, loader `FUN_1407fe270`), that does
  not take the target for an enemy (slot 125; a slave owned by the looker's faction never is), asks the test for a target in slave state 1, not caged, whose owner faction is the
  looker's or none and whose owner hand is not null. It fires when the looker's spot value (`FUN_140853620`: the sight test's v when at least 0.01 and the ray is clear, else 0) is
  above 0.05 (`DAT_141696c74`): the looker says event 36 ESCAPING_SLAVE_SPOTTED to the target and the target's slave state becomes 2. No timer and no distance of its own. The test
  (`FUN_140855a80`) holds when the target:
  - sneaks out of a fight (`isStealthMode`, `FUN_1405c9750`; a sneaker reaches the sight pass only once spotted, [spotting a sneaker](perception.md#spotting-a-sneaker));
  - has an owner hand that resolves to nothing and is not in a bed or cage (Character `+0x2f8` 0), unless it is a character hand whose character the character table
    still finds with no object at `+0x1d8` or with its byte `+0xf0` clear (then the tests below run without an owner: the walk test is rows 35 / 127 or not looking like a slave);
  - wears no shackles (`FUN_1405c8a10`: the item in the boots section, else in the body section, answers slot 94 non-null; only `LockedArmour` overrides it, returning the item
    itself, so shackles count locked or not);
  - walks away from its owner (`FUN_140852750`): its current task (Character `+0x648` -> `+0x68`) is 35 Running away or 127 Run away hometown; or the task's position (Tasker
    `+0x58`) is non-zero, farther than 250 (`DAT_141fedd00`, no writer) from the owner and farther from it than the target stands, the target's movement heading (`+0x640` ->
    `+0xd0`) does not point at the owner (dot product with owner minus target not above 0, `FUN_1409b1960`), and the target is outdoors on the ground floor (floor below 1 and
    building hand null), or farther than 250 x sqrt 3 (about 433, `DAT_14168a254` 3 on the square) from the owner, or does not [look like a slave](#prisoner-fate-and-slave-rows)
    to the looker (`FUN_1405a6bb0`);
  - or, shackled and not walking away, is in a fight whose target (CombatClass `+0x2a0`, else the first of `+0x200`) is a character of a faction allied to the looker's
    (`FUN_140998790` -> `FUN_1406b2630`).
  The walk test's exemption `FUN_140852700` (no order queued and job 187) reads job 187 on the looker ([above](#slave-work-shout-and-capture)), so an obedient slave is tested
  like any other. A task's position is the one given to the Tasker factory (`FUN_14032ebd0` stores it at `+0x58`): a player order's point (`FUN_140508380`, from
  `FUN_1405d20d0`), while the role lists' goals, the Slave goals included, are made at the zero point (`FUN_14026b530`, `FUN_14026b790` -> `FUN_140330530`). A planned
  step has its goal's point (**Verified**: `FUN_14050fe10` hands the goal tasker's `+0x58` to the plan's root node, `+0x48`; the node expansion `FUN_14051bae0` gives each child
  its parent's; each step's tasker is made at its node's point), so the walks of a slave's own job goals (to its workplace, its master, a cage) never pass the walk test.
  The orders' points (**Verified**, disassembly of the right-click dispatch `FUN_1407fc6e0` and of `FUN_1407fae70`, `FUN_1407fa650`, `FUN_1407f9e20`, which hand
  their point on to `FUN_1405d20d0`): a ground move's point (29, scattered round the click); a complete building's default order (its vfunc `0x418` row, or 76 Pick
  lock with Alt, 207 / 107 / 108 at a cage) at the building's position (vfunc `0x40`, `+0x48`) with the terrain's height there (`FUN_1409b32f0`). Every other dispatch
  passes the zero vector: an unfinished building's 2 Build and a damaged one's 95 Repair, a container's 26 Loot and the 29 walk to it without Alt, an item's 3
  pick-up (`FUN_1407fb3a0`) and walk (`FUN_1407fc440`), the orders on a character (`FUN_1407fb410`), and a verb picked from the held right
  button's menu (`FUN_1407a7f10`, through `FUN_1407fa650`). The walk to a barred door (no Alt) is a 29 move made at the door's
  `getPositionMarker` from the zero point (`FUN_1407fa850`, vfunc `0x470` `FUN_14054b850`: its marker, or of 2+ use nodes the one nearest the
  world origin; [lie spot](locks.md#cages-and-beds)); Meitou: `LockSystem.DoorPoint`.
  **Observed** (harness, 1.0.65, the task tasker's `+0x58` read after
  each right click): three clicks on different points of an Iron Resource gave its walk step the node's own position each time, three clicks on a
  door the door's one point, while clicks on a plain building (the Hub's bar) or a wall gave each its own point, the cursor's hit on the wall
  at the hit's height: a building with no order of its own takes a move to the clicked point. Event 36's Holy Nation line ("Escaped holy
  nation slave", 40885-Dialogue.mod, in `Npc MILITARY Holy Nation Law 3`) is "Escapee! /SEIZE/ /HIM/!" with DA 6 ATTACK_CHASE_FOREVER and DA 33 CRIME_ALARM. Meitou:
  `EscapingSlave` from the sight pass (`SightCrimes`, [sight](dialogue.md#ambient-conversations); after 36 a slave still escaping and blown gets 36 again, re-tagged when of
  the looker's faction or none, and an ex-slave (state 3) still blown gets 40), else from `ArrestSystem.CatchSlave` ([simulation](../simulation.md#arrest-and-jail)
  "Slave catching"); it reads the running order's `TaskPoint` as the task
  position and none for its job goals, and while the owner is not known (no master squad, or one still to load) tests
  nothing past the shackles but standing outside the looker's town (engine).
- **States 140 and 16** (**Verified**): 140 `target swimming` = `FUN_140598ec0(ai, target hand)`: the hand resolves to an object (else false) and `FUN_1405c7fd0(object)` is 3, i.e. the target's water state is deep water (the HUD's Swimming). 16 `isAggressionTowards` = `FUN_14059de10(ai, target hand)`: only for a character hand (type 1), true when that character's byte `+0x2b0` is set ([combat](combat.md): the immediate-melee flag), so it means "the target is being meleed right now", not an aggression relation. Rows with `!140`: 25 First aid, 249 Splinting, 60 Repairing, 4 Attacking, 64 (which also has `!16`). Meitou's planner target is a position, not a character, so 140 and 16 are not wired; those rows are run by the first aid, repair and combat systems, which do not read them.
- **Nests and the town list** (`FUN_14092d850`, [factions](factions-squads-towns.md)): one town and one nest get the full step per frame (cursors `DAT_142135440` / `DAT_142135438`), so a loaded nest makes at most one squad every N frames, N the nests in the list. Meitou's nests top up on their own look (engine choice: the throttle is the look cadence, not a cursor over the list).
- **`BuildingFinder_SlavesToProcess` accept** (**Verified**, slot 0 `FUN_1408db680` -> `FUN_1408db510`): a building with vfunc `0x300` non-null whose owner faction (vfunc `0x58`) has no player flag (`+0x250`), then a cage (function 8, vfunc `0x2f0`) of the finder's town context within a relation limit (rating <= `0x100`), `Ownerships::canIUseThisBuilding(worker, cage)` true (`FUN_140621230`: [locks](locks.md#beds)), the owner not on the character's excluded list (`FUN_1405b0290`) and occupancy (vfunc `0x4f0`) equal to the wanted flag. No taken or reserved test and no "another job works this occupant" test: Meitou's `Taken` / `Busy` claims in `CaptiveSystem.ProcessTarget` are an engine guard against two processors. Meitou uses `FixtureRegistry.CanUse`.
- **The food finders skip failed stores** (**Verified**, `FUN_1408dac20`, slot 0 of `BuildingFinder_LootFoodAndStuff`): a building in the looker's give-up list (`(character +0x650)->+0x20`, tested by `FUN_1405b0290`, the list `FUN_1405995d0` also reads and a failed walk fills with 20 s) is not offered. Meitou: `TownDutySystem.Store` skips a store in `CharacterCold.Ignored` and a food errand whose walks all fail notes its store there.
- **Processing a slave shaves its head** (**Verified**): `Task_ProcessNewSlave`'s end `FUN_14035aa20`, for a human captive (vfunc `0x250`),
  asks Character vslot 124 (`0x3e0`, KenshiLib `isHeadShaven`): RECAPTURED_A_SLAVE (37) when the head is shaven already, else
  INTRODUCING_NEW_SLAVE (35). It then sets slave state 1 and shaves the head (`CharacterHuman::shaveHead(true)`, `FUN_1405b24a0`).
  RECAPTURED_A_SLAVE also comes from the cuffing task ([capture](#slave-work-shout-and-capture)).
  - Vslot 124 returns 0 in `Character` and `CharacterAnimal` (`FUN_1405e1f20`). `CharacterHuman` overrides it with its appearance's `shaved` (`FUN_1405b24c0`:
    `animation` `+0x448`, `appearance` `+0xe8`, `shaved` `+0x168`; RTTI vtables, KenshiLib offsets).
  - An ex-slave's hair grows back when it goes free after 4 days (`StateBroadcastData::periodicUpdate` `FUN_1405a4f50`, `shaveHead(false)`).
  - Opening the character editor in play (mode 1) grows back every listed human's hair at once (**Verified**, decompile: the constructor
    `FUN_1405f4dd0` calls `shaveHead(false)` at `0x1405f58cf` for each character with a human body when its mode is 1; the mode-1 openers are a
    surgeon's DA_CHARACTER_EDITOR (DA 11, `FUN_140680560` -> `FUN_1407f3670`), DA 3 recruiting and animal buying). So visiting a plastic
    surgeon restores a shaven head, even if the editor is then cancelled. Meitou: `InPlayEditorOpened` -> `CharacterEditing.GrowHair`.
  - Meitou: `CaptiveSystem` fires 35 or 37 and shaves `CharacterCold.Shaved`, saved as `shaved`. The look is built with the character's shave
    (`CharacterOptions.Shaved`; the CHARACTER's `shaved` for a new character and a loaded one without a state record): no hair, and cut horns
    on a mesh with `bone_horns_top_short` (Meitou follows the one appearance
    flag). It is built again when the shave changes (`CharacterAssembly.MatchShave`: processing, spawned slave squads, hair grown back) and on
    load. **Observed** (1.0.68): a player character processed in a Slave Traders cage shows a bald portrait at once.
- **Row 14 Idleness does nothing** (**Verified**): the factory builds it as the blank task (default case), the chooser `FUN_140510ef0` tries the default plan after tiers 3, 2 and 1, and when no goal is chosen at all calls CharMovement vslot `0x98` (`FUN_14065fc70`, the mover reset: the target position is overwritten with the current one, velocity and step zeroed, the path handle cleared, the destination hand reset to none, the move flags cleared). So an NPC with nothing to do stands where it is; no stroll. Meitou: `AiBehaviour.Mill` acts as the idle task (no wander round the post).
- **Body state `+0xb4` of the status object** (**Verified**): 0 awake, 1 asleep (set by `Task_UseBed` and by `Task_SleepOnFloor` `FUN_140348170` with the fake flag `+0xa3` clear), 2 asleep for 261 Hiding (`Task_SleepOnFloor` with the flag set); the end functions clear it. The only readers found are the hearing test `FUN_140857500` (the hearing range is multiplied by a factor only at 0, so 1 and 2 hear alike; event 47 ALMOST_WOKE_UP is chance-fired only at 1) and the sleeping desire below. So 261 differs from 175 only in not firing event 47; no base package uses 261 and Meitou does not act it out.
- **Row 98 Sleeping's desire** (AI slot 30 `FUN_1405a0880`, **Verified**; the planner drops a node whose desire is not above 0, so a 0 makes 153 -> 98 a dead end): 0 when the character carries someone (Character `+0x348`, the byte the character tick clears with the carry flag `+0x3d4`) or its race is a robot (`+0x7c`); 0 when the danger score (AI slot 28 `FUN_1405a0b50`) is above 0: 2 with an enemy sensed (AI `+0xbc`) or a character on its threats list (AI `+0x80` is that list's count: SensoryData `+0x50`, whose add `FUN_14016af10` keeps the count at `+8`, **Verified**), 1.5 with an alarm of its town near it (`FUN_14092a810`), 1 with a sensed neutral or enemy (filter 6, not 0x208) that it hears now (entry `+0x39`, `FUN_1408557f0`) in the same building when it stands in its own home (Ownerships `+0x38`); else 0, but for a player-faction character the protect allies desire (AI slot 14, `FUN_140599b90`). Row 208 Getting out of bed! has this danger score as its desire (AI slot 28, **Verified**: registration in `FUN_140319a60`), so goal 208 wants a sleeper up only for an enemy it senses, an attacker, an alarm its town's finder takes within 375 ([town alarms](economy.md) has the finder's rules) or a neutral or enemy stranger it hears in its home; a fight between characters that are not its enemies makes 208 want it up only through an alarm. Another goal that outscores sleep gets it up too (through the get-up rows 116 and 257; **Observed**, from the planner rules). Then for a character of a faction without a player flag: 1 while it lies in a bed (status `+0xb4`, set to 1 by every update of `Task_UseBed` `FUN_140347950`, with the time in `+0xc0`); 0 when it is in its home and knows (`FUN_140855960`, flag clear) a neutral or enemy entry (filter 6, not 0x208) in the same building; for an animal (Character vfunc `0x248` returns the object itself, 0 for a human) 0 within 180 minutes of `+0xc0`; 0.3 within 20 minutes for anyone; else 1. The player-faction branch is 0.1 when the character has a status town (`+0x88`) whose faction (vfunc `0x58`) has the player flag (`+0x250`), or stands in a building (its `isIndoors` handle, vfunc `0x1d8`, resolved by `FUN_140792910`) whose faction has it (**Verified**, decompile; so not in the wild, nor outdoors in another faction's town), its organic first-aid need (`FUN_140643ca0`, medical `+0xac`) is 0 or less and its rested level (medical `+0xb0`, read through the AI's `+0x318`; state 72's field) is at most 0.9 (the float at `0x14168a25c`), else 0 (the two medical tests **Verified**, decompile); so a player character with an unbandaged wound, or with every part above 90 %, does not go to bed (Meitou: `ProductionSystem.WantsBed`, `InPlayerPlace`). Meitou: `AiSystem.SleepingDesire` in the planner's node desire (`CharacterCold.BedUsedHours` stamped by `FixtureRegistry.HoldSleepers`; a player-faction character, `DecisionSystem.Decides`, takes the player branch, `AiSystem.PlayerSleepDesire` on `ProductionSystem.WantsBed`, and `AiSystem.SleepDanger` its slot-14 tail, `ProtectGoalDesire`; the alarm test stands in for `FUN_14092a810`, **Observed**; the danger score's home-stranger branch takes only an entry heard at the last look (`FUN_1408557f0` returns the entry's `+0x39`, **Verified** by decompile), the sleeping desire's any entry it knows (`FUN_140855960`, flag clear)). **Observed** (headless probe, #1403's save): two Rebirth slaver guards whose beds stand outside their house's indoor volume stay in bed while the strangers in the house are only seen; taking any known entry for the danger, they got up and lay down again every 15 ticks. Goal 208 (`get out of bed when in trouble`, tier 3 in the data, listed by 24 base packages; **Verified**, `re/gamedata_base.txt`) is a candidate only while the character lies in a bed (the scorer drops it once its list A `!83` holds, `Task_GetOutOfBed` being of the base finished test); its plan is the row alone (no finder, no effect, list B 45), so a sleeper in danger gets up even when no other goal plans, and then chooses again. Meitou: `Locks/WakeGoals.cs` (registered by `BedSystem`), desire `AiSystem.SleepDanger`; the act-out is the get-out-of-bed every goal but sleep makes first (`AiSystem.Act`).
- **Shout** (188, `Task_TalktoPlayer`, slots 1 and 2 `FUN_14034c5a0` / `FUN_14034c7c0`): the event is the row's (TaskData `+0x130`: **Verified** 0x26 for 188, 0x27 for 194 and 218, 9 for 158 and 283).
  Start fires it at the target (`FUN_140684990`); each update walks to the target (vfunc `0x3b0`), repeats event 9, gives up after 25 minutes with event 60, and ends when the dialogue is free.
  The slavers' event-38 lines ("shout at slave worker": chance temporary 10, six lines) are in "slaver guard MAIN" and "Holy Nation Paladin".
  **Observed** (probe, state 0.5 live check, the 10 workmasters of Rebirth, N = 1): a workmaster on 188 keeps it with one slave as target for
  long spells (one to three targets an hour), with order `move_on_free_will` at 72 of 75 checks and `send_dialogue_signal` at 3, and none ever
  takes `stay_in_home`. Its walk runs while the slave moves faster than 20 ([pathfinding](pathfinding.md#running-after-a-moving-target); Meitou `FollowSlave`). Meitou (engine choice): the Shout job keeps with its slave and says the event again at each think turn (the stand-in for the AI update whose plan restarts the task) until its worker speaks,
  then the next job picks a slave again ([simulation](../simulation.md)). The original's `isDialogDelivered` is not that test: it is true
  without a Dialogue object, else whether the event was delivered in the speaker's town ([dialogue](dialogue.md)). Undelivered, the plan restarts the
  task an AI update later: row 188 has no `+0x16` (its registration in `FUN_140319a60`), so the plan step ends it on its false list B (`FUN_14050d970`) and the
  chooser plans 159 again, whose start fires 38 (**Verified**). The delivery entry (Dialogue `+0xf8`, one per event: the town it was delivered in, written by the
  conversation end `FUN_140674830`, compared with the current town by `FUN_140673830`) is freed only with the Dialogue (`FUN_140674ee0`, **Observed**), so once
  a line was delivered in the worker's town, 188's list B holds there and its plan needs no 159.
- **Capture** (167): the planner chain is 167 (effect isChained 134) <- 166 Restraining (`Task_CuffTarget`; needs 38, at location, 118 TARGET_IS_UNARMED, 7 target down) <- 181 Stripping weapons
  (`Task_StripWeapons`; effect 118). The chain needs 38 `hasOneWorkingArm` (either arm, **Verified**: rows 166 and 181) and nothing else of the arms; 167 has no B list. Only the later lift (rows 213, 240, 246, 68, 170: 80 `isCarryingArmOK`, the left arm) needs the left arm, so a one-armed capturer cuffs and then leaves the captive. **Strip** (**Verified**, `FUN_14034e7b0`): `medic` for 0.8 s, then the items of the target's `hip` and `back` sections (`FUN_140747ff0`), each marked stolen from the target (`Item::notifyTheftFrom`, slot 106, as in 182, so 184 Ditching loot stores them, #3578), go to the
  stripper's worn backpack (`FUN_1405cb320`), else its inventory (slot 2, with the drop flag), and the stripper's squad sets short-term tag 6 on the target (`FUN_1406744a0`, once per item moved; the NPC looting finder skips tag-6 targets; Meitou `CaptiveSystem.Strip` sets `MemoryTag.Looted`, [carry-loot](carry-loot.md#33-npc-looting)). **Cuff** (`FUN_14034af20`): a "Restraining" bar
  with `medic`, progress += 0.1 x a per-update float of the character (`+0xc4`, read as frame time: about 10 s), full at 0.99: the cuffer says event 37 RECAPTURED_A_SLAVE to the
  target (its lines "new slave capture" / "slave recapture", no effects) and posts a world event of kind 5 (the target's hand, the cuffer's hand as owner, flag 1) to the GameWorld list `+0x5c8` (`DAT_1421346d8`). Every update, for a target in slave state 0 with no ledger entry for the null faction and whose squad's faction has `+0x250` set (the player's) or the `anti slavery` byte, the cuffer sets a pending Enslaving crime (code 1) against the target's faction through `FUN_140852c80` (**Verified**, `FUN_14034af20`).
  The world update (`FUN_140788a00` on GameWorld `DAT_142134110` → `FUN_140786e30` → `FUN_1407b65b0`, every frame) replays kind 5 as `Character::setChainedMode(target, flag, owner)` (`FUN_14032e590`, **Verified**): the chained flag `+0x320`, slave state 1, the owner hand and, for a character or squad owner, its faction as the owner faction (status `+0xe0`), job 187, and the stock `SHACKLES` put on (`SHACKLES-BODY` when a byte `+0xd0` of the boots section is 0). So a cuffed captive is a slave of the cuffer's faction at once, and 168's finder (`FUN_1408cdf50`, **Verified**: sense include 0x20 = slave state 1, exclude 0x210, owner faction = the carrier's, not carried, `+0x2f8` 0, down) takes it: row 170 lifts it (first aid first), and its goal state 115 holds while it is carried. Caging is goal 112, whose plan (108 Put in prison) needs the carrier to be carrying (47) and a cage from its finder; a cage whose building has residents and is no police station then makes the cage's owner the slave's (`FUN_140330600`, [locks](locks.md#cages-and-beds)). Neither the 167 nor the 168 finder tests for a cage, so a slaver squad far from one cuffs, lifts and carries its captives along with it (Meitou: [captives](../simulation.md#captives)).
  The packages that list 167 and 168 are slaver, guard and workmaster packages ("addon- slave catching", "wandering slaver base", "slave worker day guard", the Rebirth and Holy Nation guards).
  The base `Cage Warden` (5221-gamedata.base, the slave shops' package: Sho-Battai's `Slaver Shop` squads) lists 167 Capture Slaves but not 168 Carry
  wounded slaves, in its Leader and Squad lists alike, and rebirth.mod's edit of it adds none (**Verified**, merged records under the base files and
  under the #2206 report's load order, all but its local `-KCF autogenerated patch-.mod`); rebirth.mod's own `Cage Warden copy` (1533841) lists both. The
  cuff task ends with no lift (`FUN_14034af20` ends the task after posting kind 5) and 112's desire is 0 while the captor carries no one, so a shop's
  capturer leaves its downed captive where it was cuffed, and the shop's watchers process it there (183 / 182 need no cage). The package's Slave list
  holds 172 Slave get in Cage. **Observed** (probe, #2206 save, Sho-Battai): a City Hero cuffed at the gate by a `Slaver Shop (Custom)` guard and
  processed there by a Slaver Boss lies bandaged and knocked out at the gate for over 90000 ticks, nobody of the slave shops lifting it.
- **Looks like a slave**: processing (182) makes state 120 TARGET_LOOKS_LIKE_A_SLAVE true. The watchers' "needs processing" test `FUN_1408ca3d0` (**Verified**): a character with no owner needs it; one with an owner who is not an ally (`FUN_1406b2630`; same faction counts), carried, dead or an animal (vfunc `0x248`) never does; one with an owner of an
  allied faction needs it unless its slave state is not 2 or 3 and vfunc `0x3e0` is true and `FUN_1405a6bb0(platoon, character)` holds. That function (**Verified**, whole body): an animal is fine, NPC
  class 1 or 5 is not; when the watcher's faction lacks `allow slaves weapons` (faction byte `+0x30`), a held weapon or an item in a weapon section (back, hip) fails it; then the torso and leg slots (inventory sections 5 and 6) must each be empty, a slave garment (`stigma` 6) or an item of the `slave clothing` list of the faction of the character that owns the AI task system (the **watcher's**, `+0x240`, not the slave's owner; processing, `FUN_14035aa20`, reads the same worker-side list; the status-panel level `FUN_1405a51e0` is a separate function that keeps the owner list); then the shackle slot (section 9) must hold shackles (true; slot `0x2f0` is non-null only for `LockedArmour`, which returns the item itself, locked or not) or be empty (true only for `LockedArmour` on the torso on a shaven head, vslot `0x3e0`); so shackles count worn open too (Meitou `LockSystem.IsShackles`).
  The sections are `Inventory::getSectionOfType(AttachSlot)` (`FUN_140745ef0`): 5 body (Meitou `armour`), 6 legs, 9 boots, each read at its item. So an empty
  list passes only a slave in shackles, or a shaven one in torso shackles.
  Callers: `FUN_1408ca3d0` (needs processing: a slave of an allied owner is left alone when its head is shaven and it passes this test; Meitou
  `CaptiveSystem.NeedsProcessing` and `LooksLikeASlave`; **Observed**, a local probe's state 0.5 hold, Rebirth, N = 1: the save's 32 NPC slaves are all shaven, and
  the original's watchers processed only the two escaped player characters in an hour), the state-120 evaluator `FUN_1405a6f60` (not wired in Meitou), the sight pass's town-intruder test `FUN_140852240` (`SightCrimes`), and the escaping-slave walk test `FUN_140852750` (Escaping slave spotted, below).
- **Cage memory**: `Task_PutInSomething` for a cage (`FUN_140358670`) makes the prisoner's squad remember the putter as captor (`FUN_140673a20(prisoner, putter, 5)`) and calls `FUN_14067aca0` (Meitou `DialogueSystem.Forgive`, also run by processing a slave and by Task_ReleasePrisoner `FUN_1403570a0`: the prisoner forgives the releaser, and a booking releaser forgives the prisoner; **Verified** argument order), which
  adds nothing to a slave list: it clears the short-term tags TEMP_ENEMY (4), criminal (7) and aggressor (2) on the prisoner in the putter's squad memory, in the memory of every ally its sensor lists and in every platoon of its faction (`FUN_140289400` over `FUN_1406788d0`, **Verified**), clears the ENEMY bit of the prisoner's entry in the putter's sensor and empties a list of the putter's town. [Squad memory](dialogue.md#squad-memory) has the other writers. Engine choice (#599): Meitou's caging also clears TEMP_ENEMY on the putter's faction in the prisoner's squad memory (`DialogueSystem.Captured`). Left set (as the original does; **Observed** in the #599 save: 23 tags on Mongrel guards from the arrest 7 hours earlier), a released player character on Hold or with job 16 attacks its jailers on sight, which the police-hit rule books as an Assault.

## Desire and commitment

**Observed** (TaskData constructor `FUN_14061d350`, registrations in `FUN_140319a60` parsed for all 253 rows, scorer `FUN_14050df10`, `AITaskSytem`
vfunc 5 `FUN_14050caf0`). TaskData fields: +0x108 desire (a member function, nearly always a virtual of the `AI` object: `mov rax,[rcx]; jmp [rax+slot*8]`);
+0x160 target finder (returns a factor, mostly 0 when it found nothing, a constant for 38, 268 and 157 ([town goals](#town-goals)); the desire is multiplied
by it when the row has an effect, `FUN_14060fd80`);
+0x18 / +0x1c commitment minimum / random range in game hours; +0x20 commits; +0x34 crowd factor (default 1); +0x3c is read by the senses
(`FUN_1408529c0`).
+0x15 never finished (**Verified**, the registration's `*(short *)(row + 0x14) = 0x100` or `0x101`, the latter also setting +0x14): rows 20, 22, 25, 26, 31, 36, 37, 38, 39, 44, 47, 51, 60,
62, 97, 141, 146, 147, 149, 150, 153, 157, 165, 171, 175, 180, 222, 234, 236, 239, 249, 253, 258, 261, 268, 269, 289. The factory (`FUN_14032ebd0`) acts out 26, 147 and 165 with
`Task_Loot_Order`, `Task_Stumble` and `Task_TownStalker`, whose slot 4 does not read the byte; the other 34 with classes whose slot 4 is the base one (`Task_Blank` by default)
(**Verified**, the factory's cases and the vtables; Meitou `TaskDataFlags.NeverDone` on those 34). It is read by the
base `Tasker`'s slot 4 (`FUN_14032dee0`) and the move and door tasks' (`FUN_140332130`); the other classes' own tests ignore it (**Observed**: these two functions are the only
byte compares at `+0x15` in the exe's code). Readers and every class's test: [finished tests](#finished-tests). A row with an empty list A and no effect never holds
there (`FUN_14060f570` answers false), so for 180 Man the gate the byte changes none of the list-A tests.

- Score = desire x goal weight x crowd^n; x1.25 for the current task. The count reads the squad blackboard's entries, which the goal setter writes at once (Claims in [Perma-jobs](#perma-jobs)); Meitou
  counts a squad again in the serial step of the tick a member takes or leaves a goal with a crowd factor (`AiSystem.CountCrowd`). For a committing current task the
  score is at least 0.4 until the commitment ends and at most 0.05 after it, so the character moves on (a row with `+0x21` is cleared at its end instead, [below](#desire-and-commitment)). Then, while the running task (the plan's current step) answers
  slot 4 false and the score is below 1 (`DAT_14167c308`), x1.25 again (`DAT_14168ba14`; **Verified**, `FUN_14050df10`). Man the gate at its desire 1 and the Gate guard packages'
  weight 1 (val2 0, **Verified** data) scores 1.25 as the current goal, so this never applies to it in the base data. The job and order passes have no x1.25 at all (their
  keys are list places, `FUN_14050e5b0`, `FUN_140510920`). Meitou: [finished tests](#finished-tests).
- Commitment: when a committing task becomes current, end = now + min + rand x range. A candidate that is not the current task has its finder hand
  (Tasker `+0x38`) reset to none once it scores above 0, before it is chosen, and a candidate whose plan fails has it reset in the pick; its target `+0x10` stays in both (**Verified**,
  `FUN_14050df10`, `FUN_140510650`). So a newly chosen goal gets a fresh finder result. Only rows 35, 37, 38, 43, 47, 52, 65, 118, 127, 153, 157, 190,
  221, 239, 240, 248, 255, 268, 275 and 280 write the commitment fields in their registration; every other row keeps the constructor's 0 and never
  commits (**Verified**, `FUN_140319a60`, `FUN_14061d350`), so no town or captive duty goal commits.
- Desires (`AI` vtable slots): 19 = 1, 39 = 0.1 (Idleness), 40 = 0.25 (Patrolling, Patrolling town), 41 = 0.5 (Stand at node, Shopkeeper, Static guard,
  general node), 48 = 0.01 + 0.4 x rand (Wandering town, Staying home, Sitting around, Static town guard, Shopping 119), 43 and 57 = 1, 47 and 58 = 2, 46 = 1.5. Of the 253 rows 123 desire 1.0 (111 on slot
  19, 10 on 57, 2 on 43) and 104 call a function that reads state (sleeping, following, retreating, turrets, Shopping 118: 1 until the shopping list is
  done, see its entry below; **Verified**, every registration's stub followed to its function in the exe bytes).
- Shared desires (**Verified**: the desire member of each registration in `FUN_140319a60`, the thunks' AI vtable slots, `FUN_1405a33f0` decompiled):
  rows 98, 153, 175, 239 and 261 have Sleeping's desire (AI slot 30, [row 98](#slave-work-shout-and-capture)), so Sleeping on ground weighs danger and the last sleep
  as a bed does. Rows 31, 40, 44, 141 and 289 have Following's (AI slot 15): 0.5 (`DAT_14167e8d8`) times the followed character's StateBroadcastData
  `+0xa8` (`followMe`, KenshiLib name), 1.0 when the target does not resolve. `followMe` (**Verified**, the AI update `FUN_1405a4ae0`) is the
  character's current goal's TaskData `followMeWeight` (`+0x30` of the `AITaskSytem` `+0x1c0` goal's TaskData; 0 without one), raised to 0.1
  (`DAT_14167fad0`) when below. The weight (**Verified**, the 24 writes after their rows' registration calls in `FUN_140319a60`, read in the disassembly;
  the constructor `FUN_14061d350` leaves 0.01): 1.0 for 22, 24, 36, 39, 53, 101, 103, 127, 128, 129, 130, 165, 176, 192, 215 and 248 (patrols, wanders,
  travel, a squad fight, announcements, retreats); 0.5 for 35 Running away; 0.1 written for 19, 37, 43, 153, 239, 255 and 275. So a member follows a
  patrolling or travelling leader at 0.5 and one idling, at home or asleep at 0.05. **Observed** (a local probe's Sho-Battai hold, 2026-11-09): skimmer
  packs (`animal agressive patrol nocturnal`, whose Squad list holds Animal Sleep from its sleep add-on and Follow leader at the same weight) sleep with
  their sleeping leader, while members follow a patrolling one. Meitou: `AiSystem.FollowDesire` with `FollowMe` (each character's value stamped in the
  serial schedule step from its mind's goal, else the row of its running order, job or goal; `TaskDataTable.FollowMeWeight`) and
  `AiSystem.SleepingDesire` for 153, 239 and 175 (153 / 239 times their bed finder's 1, 0 without a bed). `AiSystem.FollowFactor` checks the resolved mission target, slave owner or squad leader, as movement does;
  leading its own squad does not prevent a slave from following its owner.
- **253 Following (urgent escape)** (AI slot 16 `FUN_140597900`, **Verified**; Rebirth's `follow mission target (for urgent escapes)`, targeting
  SQUAD_MISSION, a Leader goal of `Escaping slave- work together BASE`): clamp((d - 70 f) / (130 f), 0, 1), d the follower's distance (its position as
  the AI update stamps it, status `+0xc8`) to its target; f = 2, but 1 while the target's mover runs away from it (`FUN_14065ee70`: current speed
  CharMovement `+0xb8` above 0.85 of its top speed `+0xb4` (copied from `+0x3a0` -> `+0x19c` by `FUN_140660dc0`), and its
  destination `+0xdc` over 50 from the follower and, squared, over 1.2 times the mover's own squared distance to it). So an escort lets a walking
  target go 140 to 400 ahead before it fully wants to follow, a running one 70 to 200. Meitou: `AiSystem.EscapeDesire` on the last tick's velocity,
  `CharacterHot.MaxSpeed` and `Goal` (flat distances for the destination, which has no height here).
- More desire stubs (**Verified**, the registration stubs' bytes in the 1.0.68 exe, `jmp` to an `AI` vtable slot): 184, 202, 219 and 41 share slot 47 `FUN_1406415d0`
  (2.0); 155 and 197 slot 31 `FUN_140795f80` (1 while the squad's house-locked flag `+0xe8` is clear); 283 slot 71 `FUN_1405998b0` (1 while the home building resolves and
  is not public, else 0); 255 Reigning slot 67 `FUN_140597c20` (1 for its squad's leader, the active platoon `FUN_140791b10` `+0xa0`, else 0, so no
  other member sits a throne; Meitou `AiSystem.FinderFactor`, `TownPlaceClaims.ClaimSitting`); 243 slot 26 `FUN_140597cb0`; 177 and 238 slot 62 `FUN_140597ae0` (0 while the posture is not 0, else 1); 58, 250 and 57 the stub `LAB_1400442d8`,
  a `jmp` to `FUN_140998410` ([medic jobs](#medic-jobs)). 270 Assaulting town slot 68 `FUN_140597a20` (stub `LAB_140003413`): 1.0 when the current town is a
  `Town` (`isTown`, vfunc `0x268`) whose owner faction is the player's (`+0x250`) and no ally of the character's (`FUN_1406b2630`), else 0. The registration
  sets `+0x120`, so the effect test holds without asking the finder (`FUN_14050c8e0`), and list A 90 holds on the goal's own hand, empty for targeting
  SPECIFIC (`FUN_140597160` is true without a target): the scorer's finished test (`FUN_14050df10` -> `FUN_14060f570`, `FUN_14050c8e0`) drops 270 as a
  candidate on every pass, so it never outscores 254 (weight 1.6) in `Cannibal raid assault town` despite its 2.0; it runs only as a provider of 90. 254's desire `FUN_1405a1280`: 0 while carrying or when two squad mates already carry; in its home town (status
  `+0x88` equal to the ownership town `+0x30`) the carried-body cage desire `FUN_1405a0f10` x the free-cage finder `FUN_1408d0d30`; elsewhere 1.0. With 254's empty target
  that cage desire is 0 while the running package's (`+0x48`) mission town hand `+0x8` is set and differs from the town it stands in (`FUN_1405944e0` compares the hands), else 1.0. 132's desire `FUN_14059a600` (exe bytes) has the same two zero tests,
  else 1.0. What the two make of 254's plan: [carry-loot 3.2](carry-loot.md#32-goals-and-their-target-finders).
- **Rows on the way** (**Verified**: the functions named, decompiled; constants from the exe bytes). The planner makes a child node at its row's
  desire member (`FUN_14051bae0`), so of the 104 function rows the 42 a plan can reach (a provider whose list A holds a state some row's list B or
  effect wants) are weighed there; the other 62 are goals only. Besides those above: 28 Standing (`FUN_140317bd0`) 1.0 while `canGetUp` (45) holds,
  else 0; 65 Getting up (`FUN_140598c80`) 0 at a posture other than 0 unless it is getting up (Character `+0x278`), else 1.0; 52 Waking up
  (`FUN_140598cc0`) the same for a posture above 2; 59 Get ready (slot 34 `FUN_14059a260`) 0 unless it can get up, then 1.0 with state 38, else 0.05
  (`DAT_141696c74`); 80 Unlocking door here (slot 27 `FUN_140599100`) 0 for the player's faction, else 1.0; 257 (slot 29 `FUN_140599160`) 0 out of a
  bed, in one slot 28's danger plus 1.0 when medical `+0xb0` (the rested level, as state 72 reads it) is above 0.9; 4 and 227 (slot 53 `FUN_1405a4260`)
  0 on a caged target or with no usable arm; crippled 0.1 with a threat within 40, else 0.0001 (`DAT_14169c3c4`) in Block (CharStats `+0x128` at posture
  0) or Hold, else 0.1 for the player's faction or a unique character (the record's `unique`, `FUN_140506960`), else 0; holding (`+0x12b`, not
  sneaking) only for a character target within 500 flat (`FUN_1405a3080`) that is itself (the hand compare is `!=`, vfunc `0x10` `FUN_1400cd0b0`) or
  whose states 59 and 60 hold; then 1, x0.1 Ranged, x0.5 squad not intact. 123 and 272 (slot 37 `FUN_1405992f0`): slot 36's aggression with fewer
  than 2 squad mates on the sub-target (`howManyGuysWorkingOnThisSubTarget` `FUN_1402690e0`), divided by their number from 2 to 8, 0 from 9; 290
  Bashing gate has slot 19's 1.0. 156 Entering / 200 Leaving building (`FUN_140317c00` / `FUN_140317c40`): 0 / 1.0 inside the target building (state
  107), else 1.0 / 0. 92 Collecting resource (slot 22 `FUN_1405a6860`): a loose item 1.0 while on the ground (`+0xd8`); a building with a storage its
  first stored item, or with none and of another faction its first produced one, 0 without; 0 with no room for it (`FUN_1405cb520`); 1.0 out of a
  town (Character vfunc `0x78`, status `+0x88`); in one the ditch finder `FUN_1405a59a0` over that building's output (1.0 found, else 0; 0.1 for
  building function 6): it reads the building's records, not what the character carries, and its [storage pick](buildings-production.md#hauling)
  takes a machine's input too, so a farm short of water makes a well worth a trip (Meitou `FillDemand.Finds`, with the pick's owner test; engine
  choice: a building the storage rules forbid the character to put the item in does not count).
  247 (slot 23 `FUN_14059a110`): 1.0 with room for the target item's (or the building's first stored) record. 112 / 281
  (`FUN_1405a1140`) 0 unless carrying. 152 Operating automatic machine (slot 21 `FUN_14059df00`): 1.0 when the building takes the character as an
  operator (vfunc `0x500` `FUN_1400f7c90`: one already, or under `max operators`; never at an automatic machine, whose raw `max operators` 0 lets
  `tryOperate` take nobody), its output is full (slot 175), or the item of one of its inputs with room (slot `0x568` `FUN_140299b60`) is carried
  (Character vfunc `0x178` `FUN_1405cb5b0`, inventory or backpack) or found by row 94's finder (`FUN_14059d9b0` through the cache `FUN_14060f1d0`), else 0. The order step (`FUN_14060fd80`) asks the same
  members. Meitou: `TaskDesires` (every row's member), `RowDesires` (the 42 and the three function rows an order owner takes, 52, 152 and 248; the
  check at load refuses a missing one) for `PlanContext`, `DoorPlan`, `GatePlan` and `OrderDesire`; the sleep order, Meitou's 98 for the original's
  258, weighs 258's 1.0; 248 as a goal its slot 32 (`AiSystem.AssaultDesire`), 28 its `canGetUp` (a starvation knock-out is the medical tick's).

| Type | Commitment (h) | Crowd |
|---|---|---|
| 37 Wandering town, 118 Shopping | 0.25 + r x 1.5 | 1 |
| 43 Staying home, 255 Reigning, 275 Sitting around | 0.2 + r x 0.8 | 1 |
| 38, 268 Static guard | 0.1 + r x 0.5 | 1 |

38 and 268 Static guard's finder (`FUN_14099edd0`, **Verified**; the registration stubs `FUN_14099f650` / `FUN_14099f670` call it with the indoors flag 0 / 1, which only reaches the node search; 157 has its own, `FUN_14099f1a0`) returns the factor 0.5 (`DAT_14167e8d8`) on its normal exit (nodes via `FUN_14099e920`) and 1.0 only on its visitor branch: a building of type 1, 3 or 8 whose faction is real and whose vfunc 0x290 holds, with a sensed (filter 2, 0x2a9) uncarried stranger standing in this building, then the guard post nearest the stranger. The desire 0.5 is multiplied by it (row 38 has an effect), so a guard scores 0.25; **Resolved** (RE): the building's `+0xc4` is its `building designation` (set from the first resident squad's template, `FUN_14057f1f0`; 1 shop, 3 bar, 8 headquarters by the base templates), vfunc `0x290` the `public day` flag, faction `+0x1d0` the `not real` flag; the stranger filter takes NEUTRAL and leaves out ally, KO, 0x20, 0x80 and imprisoned, then non-sneaking characters standing inside the home (the stranger's building hand, Character vfunc 0x1d8, is set and hand vfunc 0x10, `!=` (`FUN_1400cd0b0`), is false against the home; **Verified**, decompile); one is drawn uniformly and `FUN_14038ab50` (kind 2) gives the guard post nearest it, returning 0 when no unheld or self-held guard post is available. Meitou: `AiSystem.GuardFactor` (1.0 with `AiMind.GuardVisitorAt` when a guard post is available, 0 when all are held by guards standing on them, else 0.5) and `TownPlaceClaims.ClaimHomeGuardPosts`.
| 157 Static town guard | 0.1 + r x 1 | 1 |
| 47 general node | 0.03 + r x 0.1 | 1 |
| 153, 239 Going to bed | 2 + r x 8 | 1 |
| 190 Worker, 221 Operating machine | 0.5 + r x 2 | 1 |
| 240 Capture Target | 0.05 + r x 0.5 | 1 |
| 35, 280 Running away | 0.05 + r x 0.1 (+0x20 set, +0x21 clear; **Verified**, the registrations in `FUN_140319a60`; Meitou `TaskProfiles`, 280 being only an order there) | 1 |
| 127 Retreating fast | 0.05 + r x 0.15 (+0x21 clear) | 1 |
| 52 Waking up, 65 Getting up | 0.001 (+0x21 clear) | 1 |
| 248 Attacking Squad | 0.3 + r x 2 (+0x20 and +0x21 set; **Verified**, the registration in `FUN_140319a60`; Meitou `TaskProfiles`) | 1 |
| 45 Bodyguard | - | 0.9 |
| 57, 58, 125, 237, 250 | - | 0.8 |

How a commitment ends (**Verified**: the registrations in `FUN_140319a60`, `FUN_14050caf0`, `FUN_14050d130`, `FUN_14050d540`, `FUN_14050cff0`,
`FUN_14050f0b0`, `FUN_14050d7d0`, `FUN_14050d920`, `FUN_14050d080`, `FUN_140511130`, `FUN_140510650`, `FUN_14050df10`). There are two timers: the goal's
(`+0x280`), rolled by the goal setter (AITaskSytem slot 5 `FUN_14050caf0`: from now when a committing goal that is not the current one is set, and min +
r x range added on every set; the pick does not set a current goal again while a task runs, `FUN_140510650`), and the task's (`+0x288`), rolled from now
at each task start (`FUN_14050d540`, for a row that acts) whose commit Tasker (`FUN_14050cff0`: the running task, or the plan's front when the running row
does not commit and the front has an effect, `+0x128`) commits. Rows with TaskData `+0x21` as well (37, 38, 43, 47, 118, 153, 157, 190, 221, 239, 240,
248, 255, 268, 275; the short `0x101` at `+0x20`) end at the task's timer: the frame step (`FUN_14050f0b0`) ends the running task (`FUN_14050d7d0`, which
starts the plan's next step if one is queued) and asks a replan, so the next update clears the goal unless its own timer runs, and then the committed
stop plans nothing and the update clears the goal with no task left. The others (35, 280, 127, 52, 65) only leave committed mode when the goal's timer
passes: the goal stays current and the scorer caps it at 0.05. A goal row with an effect is queued behind its plan's steps ([planner](#planner)), so it is the commit
Tasker of a step that does not commit: row 98's start under 153 rolls 153's 2 + r x 8 h (**Observed**, as the planner's queue is). While the goal's timer runs the scorer floors the current goal at 0.4
after its x1.25, whatever its desire; it is scored then only on an update after the failed flag (`+0x26d`) was set, since committed mode skips its tier
otherwise. The flag is set by the plan step when the mover is idle away from the running task's target (`FUN_14050d970`, which also marks the target
unreachable) and by the task start when the front cannot start (`FUN_14050d540`); its handler (`FUN_14050d920` -> `FUN_14050d080`) zeroes the goal's
timer and asks a replan. Meitou: the goal's timer `AiMind.CommitUntil` (rolled at take-up; a goal chosen again while current is kept, not set again),
the task's `AiMind.TaskCommitUntil` (`AiSystem.StartTask` at each step start and take-up, `AiSystem.CommitStep`), `TaskProfile.EndsWithTask` for the
`+0x21` rows and `TierRungs.Begin` for the frame step's end (a replan request), the same for players and NPCs; the floor and cap in `AiSystem.Score`,
the floor ahead of the desire gate (`AiSystem.HeldByCommitment`). A front that cannot start ends the plan, which clears the goal. Engine choice: a walk the
movement gave up zeroes the goal's timer (`AiSystem.WalkOver`) but asks no replan; the act-out walks again under the give-up rule
(`AiSystem.MaxFailedWalks`), which stands in for the unreachable mark (a replan would take the goal up anew and reset the rule's count). The captive goals' look
skipped a committed character's lower goals, so it looks again at one whose `+0x21` commitment ended (`AiMind.CommitEnded`) before its next choice.

### Finished tests

**Verified**: which function is slot 4 (`+0x20`) of every `Task_*` vtable (`re/vtables.txt`), the factory's cases (`FUN_14032ebd0`), the constructors' 0 bytes and each byte's
writers (decompiled). **Observed**: the reader list (a search of the decompile for two-argument calls through `+0x20` on task objects), the clip readings (shares of a clip's
length), the meanings of state 9, of CharBody `+8` as the fight state, of the line start `FUN_140685750` and of the hand +0x80 as the campaign's lead. Slot 4 takes the task and
the character (AITaskSytem `+0x278`, the object `+8` also holds). Each reader gates a list-A test (`FUN_14060f570`, then the effect test `FUN_14050c8e0`):
- the scorer `FUN_14050df10`: a candidate that is not the current goal (another type, or either target hand differs: hand vfunc `0x10` answers "differs", as `FUN_140506b10`
  reads it) is dropped when its own slot 4 and list A hold; the current goal skips that test, and gets the second x1.25 while slot 4 of the running task (the driver
  `+0x270` → `+0x68`) is false and the score is below 1;
- the plan step `FUN_14050d970` (each AI update) and `FUN_14050f0b0` (AI slot 3 `FUN_1405965b0`, with a frame time; only while the goal does not commit or its commitment has
  passed) end the running task when its slot 4 and its own list A hold (`FUN_140513f50`, then `FUN_14050d7d0`);
- the job pass `FUN_14050e5b0` skips a job, and the order step `FUN_140510920` pops the front order, when slot 4 and list A hold; the order step asks the running task instead
  when it matches the front order (`FUN_140506b10`: same type and target).

Goals, jobs and orders are factory instances that never run (the planner builds new ones for its plan, `FUN_14050fe10`, `FUN_1405104d0`), so their own bytes hold the
constructor's 0. A byte raised together with the task's own end (CharBody slot 4 `FUN_1405c67e0`, AITaskSytem `+0x26c`) or a replan request (slot 5 `FUN_1405c6810`, `+0x26d`)
is acted on in the same character update (`FUN_1405c7c30`: CharBody slot 1 `FUN_1405c6d20` runs the task's update, then `FUN_14050d920` ends the task through
`FUN_14050d7d0` or replans through `FUN_14050d080`), so no chooser pass sees it set on a running task; `FUN_14050d920` is skipped while the character is down
(`FUN_1407d1440`), whose task update runs only on a branch of `FUN_140598c20`. The end through `FUN_14050d7d0` pops the front order when it is the
ended task's, with no platoon or chooser test, so a squadless character's ended order leaves too (**Verified**, `FUN_14050d7d0`).

| Class (rows) | Slot 4 | Never run | Running |
|---|---|---|---|
| base `Tasker` (all other classes) | `FUN_14032dee0`: +0x15 clear | as running | +0x15 clear |
| `Task_Move` (1, 29, 40, 67), `Task_MoveToDoor` and its four subclasses (82, 83, 121, 163, 199) | `FUN_140332130`: +0x15 clear and +0x94, set by every update (`FUN_140354600`, `FUN_140332910`, `FUN_140332c10`, `FUN_140332e40`, `FUN_140333170`), cleared by nothing | false | true from its first update |
| `Task_MakeAnnouncement` (103, 129) | `FUN_140333f60`: +0x78 (its line started near the target, `FUN_140685750`; update `FUN_140355770`) and +0x79 (the character's conversation then ended, `Dialogue::conversationHasEnded` `FUN_140671c60`); start and end clear both; an update that finds the conversation over but `FUN_140673830(dialogue, 2)` false clears +0x78 and announces again | false | true once announced, the conversation over and `FUN_140673830` true; it has no end of its own (list A 76 ends it) |
| `Task_MeleeAttack` (4, 227), `Task_FocusedMeleeAttack` (5, 61) | `FUN_140334230` → `FUN_14060cd80` on Character +0x648 (CharBody) → +8: CombatClass state +0x1f0 9 (no target), and no technique (+0x150) whose clip (`FUN_1405b4bb0`; 1.01 when not playing) is at 0.99 (`DAT_141696c78`) or less | same | same |
| `Task_Loot_Order` (26) | `FUN_1403343c0`: +0x7c, set when an update finds the melee threat flag (Character +0x2b0), with a replan request | false | false |
| `Task_Loot_AI` (3 on a character target, hand type 1; else `Task_Pickup`, base) | `FUN_140334460`: +0x78, set with its end once the take is done (update `FUN_14034d930`) | false | false |
| `Task_Loot_ResourcesWeHaveStorageFor` (241) | `FUN_140334590`: +0x78 after 3 s (`DAT_14168a254`, update `FUN_14034e2a0`), with its end (or a replan without a target) | false | false |
| `Task_StripWeapons` (181) | `FUN_140334600`: +0x78 after 0.8 s (`DAT_14168a178`) when the weapons are taken, with its end | false | false |
| `Task_ProcessNewSlave` (182) | `FUN_140334670`: +0x78 once the slave is processed (+0x79, after 3 s) and the character's conversation then ended, with its end (`FUN_14035aa20`) | false | false |
| `Task_GetUp` (52, 65) | `FUN_140334a10`: +0x79, set with its end: the get-up clip past 0.86 (`DAT_1416be6cc`), or at once without a clip or in a bed or cage (start `FUN_14033ca10`, update `FUN_140334a20`) | false | false |
| `Task_LiftSomething` (68, 170, 213, 225, 240), `Task_Kidnapping` (246) | `FUN_140334d40`: +0x7a, set with its end when the `shoulder lift` clip reaches 0.95 (`DAT_1416b77d8`, update `FUN_140354ff0`, which 246's `FUN_1403552d0` calls); the end `FUN_1403471e0` clears it | false | false |
| `Task_Stumble` (147) | `FUN_140334f80`: the character's AnimationClass (+0x448) has no stumble clip (+0x228) | same | same |
| `Task_TownStalker` (165), `Task_FollowAndTalk` (164; case `0xa4` always installs it) | `FUN_14033bc90`: the character's conversation has ended and so has its target's (or the target does not resolve), or its melee threat flag +0x2b0 is set | same | same |
| `Task_TravelToMissionTarget_ArmyFormation` (215) | `FUN_140349de0`: the leader of the character's platoon's campaign (the faction's war manager, +0x88, `FUN_140283500` → `CampaignInstance` slot 5 `FUN_140285820`: its lead hand +0x80, a character, or a squad's leader `FUN_140792b90`) is the character; else +0x78, which the update sets only for that leader once its mover arrived | as running (+0x78 0) | same |

Meitou (`TaskFinishes.Of`, `TaskFinished`): `TaskFinished.Fresh` is the never-run answer, asked by the done test of `PlanContext.TryPlan` for every goal but the current one
(the scorer's drop, `FUN_14050df10`). `TaskFinished.Unfinished` is the running answer, asked by the plan step for the running step (`PlanSteps`, [precedence](#precedence)) and
behind the second x1.25 (`AiSystem.Score` with the plan's step, `DecisionSystem.PickGoal` with `CharacterCold.Running`); where Meitou's plan names the goal, the act-out names
the original's task: a fight (`Attack`) is 4 or 227, or Task_RangedAttack's 262 (base) with `CombatSlot.Ranged`; a treatment 25 (60, 249 and 269 answer the same); a lift
(`PickUp`) 68; a loot its start's row; a task an engine reaction or an NPC's engine start runs its start's row (`TaskFinished.EngineRow`). Melee reads `CombatSlot.TargetSlot`
and `CombatSystem.Playing`; Stumble the hit reaction (`StumbleClip` until `StunUntil`); Talk `DialogueSystem.Talking` and `CharacterFacts.ImmediateThreat`; Formation the squad
leading its platoon's campaign (`CampaignInstance.Leader`) with the character its leader (215's list A, state 131: [StateType ids](#statetype-ids)); a move counts as updated
once its act-out has had a tick. The fight answer raises a running fight goal below 1 (the `goal-fights` golden scenario). Still different: no goal or plan step Meitou runs is
of the Stumble or Talk classes (147, 164 and 165 are engine systems), so their answers are never asked; of the Announcement class 103 is not acted out;
129's running answer is `AiMind.Announced` with state 76 (`TaskFinished.AnnouncementOver`, [campaigns](factions-squads-towns.md#campaigns)).

The order step and the job pass (**Verified**): the order step (`FUN_140510920`) pops the front order, read as the running task when it is the one running (`FUN_140506b10`),
when its list A, its effect test and its slot 4 hold, or when its desire x finder is 0 or less; the task's own end and a replan (`FUN_14050d7d0`, `FUN_14050d080`) pop the
order the running task matches too. The job pass (`FUN_14050e5b0`) skips a job whose task's slot 4, list A and effect test hold, and one whose row can run but neither acts nor
has an effect, unless TaskData `+0x14` is set (the registrations writing the short 0x101 in `FUN_140319a60`: rows 20, 22, 36, 37, 38, 39, 47, 62, 97, 147, 150, 157, 258, 268).
The effect test (`FUN_14050c8e0`) holds for a row without an effect (or with TaskData `+0x120` set), else when it has no finder or its finder scores 0 or less
(`FUN_14060f460`). An empty list A holds only for a row with an effect (`FUN_14060f570`): when its finder finds nothing, else only with `+0x120` set and the effect holding; with neither it answers false (**Verified**, decompile, and in the original 1.0.65 through the Kenshi harness: a guard carrying nothing has 137's finished, results and effect tests all true with the disposal found, so the scorer drops 137 for it; one carrying a body has results false). `+0x120` is set by the registrations in `FUN_140319a60` of the rows in `TaskDataTable.EffectFinderUnaskedRows` (Meitou `TaskDataFlags.EffectFinderUnasked`; `AiSystem.ResultsHold`). List A never pops a running order of an own-end class (26, 225, 246) and never skips a job of an own-end or move class.
Meitou (`ListTests`, `RowStates`): `OrderQueue.Prepare` pops a done front (`ListTests.OrderDone`, once per decision; a running one ends with `TaskEnd.Done`) besides the
act-out's own end (`ITaskHandler.Done`); the job step's `CanRun` skips a job by `ListTests.JobSkipped`. A list holding a state `RowStates` does not evaluate never holds; the
evaluated states are marked in [StateType ids](#statetype-ids). Rows this wires: the order rows 2, 5 / 61, 69, 72, 73, 76, 77, 78, 99, 107, 108, 140, 185, 186, 201, 226,
285, 286 (95, 96, 87, 110 and 221 never pop by it: 0 / 123 in list A); of the jobs, 45 Bodyguard is skipped while its list B (`!16 !39`, nobody threatened) holds, so its
companion 31 follows (**Observed**, #838's save headless: Miu's 45 skipped, her 31 following; a row with an effect and a finder, as 138, is never
skipped by it: its finder scoring 0 drops it anyway). A 29 Move pops by state 1 within 12 of its point, and its task ends with it: `Task_Move`'s end (Tasker slot 3
`FUN_1403547b0`) stops the mover where it is (`CharMovement` slot 19 `FUN_14065fc70`: destination and the nav agent's goal set to its position, the agent's state 0,
its velocity kept), and a queued move's start takes the walk over. **Observed** (the original 1.0.65, `kh track --motion` per frame, #2115's save, one and two characters,
four headings): the pop comes 11.5-11.9 from the point; the walker brakes 3.0-3.3 at its acceleration, facing its way, and stands 8.3-8.8 short of the point (Meitou:
`PlayerOrders.PopDone` ends the task and leaves the moves queued after it; a formation drag's move walks on to its place, `WalksOn`). A walk that finds no path or is given up blocked has no path, so state 1 holds and the move alone leaves the queue
(`PlayerOrders.WalkFailed`). Row 3 is the ground item's pick-up only; the original's container orders are 26 Loot on the container and, for a walk to it, 29 with the zero
point, so state 1 never holds and it leaves by its task's end (Meitou: `ContainerAccess.ContainerOrder`, no `TaskPoint`; it leaves at the walk's arrival). The sleep order is 258 (**Verified**, `FUN_140319a60`:
list A empty, desire 1), so it never pops by list A; Meitou's 98 order (the saved 258) takes it.

The desire half (**Verified**, `FUN_14060fd80`; each row's function from its registration in `FUN_140319a60`, its stub followed to the AI vtable slot): TaskData `+0x108`
of the order's target and point, times the finder's score only for a row with an effect and a desire above 0 (`DAT_141681b38`); of the order rows only 152 has an effect, see below. Slots 19 and 43
answer 1 (`FUN_140641550`, `FUN_1406415a0`); slot 39 0.1 (`FUN_140641560`: 76, 186, 201, 286). The rest: 3 slot 72 `FUN_140792650`, 0 while the character is down
(`FUN_1405c9e10`); 45 slot 44 `FUN_1405991c0`, 1 for itself as target or one sensed now, else 0; 225 / 246 slot 59 `FUN_14059e1a0`, 0 while carrying (`+0x348`, set at the attach
by `FUN_1405cff90`, which the lift update `FUN_140354ff0` calls past 0.4 of the clip, `_DAT_1416c16a0`, so a lift order leaves the queue there) or with the target
carried by itself, 0.5 for a target that is no character; 146 slot 35 `FUN_140598080` for the player's faction, 0 while carrying or Passive (the `+0x450` object's `+0x12c`) outside melee combat mode, else 1
(`FUN_140507c10` holds a 146); 25 `FUN_14099e0a0`, the need `FUN_140998200` with an organic kit (a player medic with none: 0); 60 `FUN_14099df10`, 0 for a medic out or dead
(medical `+0x161` / `+0x164`), else the need with a robot kit; 249 `FUN_14099dc40`, 0 for a patient that does not resolve or fights, or a medic out
or dead, else `needsSplint` of X = min(the medic's skill, the quality of the splint kit with the fewest charges in the first of its items and its backpack's holding one;
none: 0), 0.1 when a part qualifies, x the relation / 100 (at least 0.05) for another faction. The pop drops the queue's entry only (`FUN_140518ca0`); the plan step
(`FUN_14050d970`) ends the running task on its slot 4 and list A, or on its list B, never on the desire. Meitou: `OrderDesire`; a desire pop leaves the act-out
to its own end (a lift to its clip's 0.95). The decision step asks every stepping character with a front order on every tick whether it leaves (`PlayerOrders.PopsNow`), as the original's
order step runs on every AI update, and decides it then. 31 / 289 have Following's desire (slot 15 `FUN_1405a33f0`, [shared desires](#desire-and-commitment)):
0.5 x the followed character's `followMe` (at least 0.05), or 1 for a target that does not resolve, so a follow order never pops by it. 152 Auto-Haul (**Verified**, decompile of `FUN_140319a60`, `FUN_14060fd80`, `FUN_14060f460`, `FUN_1405a59a0`): list A empty, list B 2 and
!hasWeaponEquipped, effect !62 with TaskData `+0x120` set (so the effect test always holds), finder the ditch finder `FUN_1405a59a0` through the stub
`FUN_1405a70a0` (the 114 / 242 one, [ditching](#ditching)), which passes the collect flag 1 (the stub `FUN_1405a7050` passes 0). Its desire half: slot
21's desire, when above 0, times 1.0 when the finder finds a target, else 0. With that flag the finder's items are first the character's loose
materials (`FUN_140749490` over its inventory and backpack: ITEMs of `item function` 0 or 15, food but the first), less those an input of the machine
or of the machine of one of its jobs takes. At a machine (functionality, vfunc `0x3b0`, is itself) they are also its output record (slot `0x550`
`FUN_14029ba60`) when its output section is not empty (slot `0x548` `FUN_140299b00`, slot `0x580` `FUN_140296ff0`) and the machine holds some, or the
character carries some (Character vfunc `0x300` `FUN_1405a4510`, only with an output object `+0x448`); found: the nearest storage of the town that
takes one ([storage pick](buildings-production.md#hauling)). So the order leaves once neither the output nor the character holds one of these a
storage takes, or nothing keeps the desire up; a machine with no output (a fuel generator: no `produces`, so no output object, and type `+0x440` ITEM,
**Observed** in [economy](economy.md), so slot `0x550` gives no record) has a finder target only through a carried material, so without one the order
leaves at its first order step. Its plan, as 114's, is 93 Filling machine at the finder's storage. The job pass skips a 152 job by the same score
([perma-jobs](#perma-jobs)), so its inputs are the 124 companion's work. Meitou: `OperateOrder` gives 152 on an automatic machine; `OrderDesire` and
the job's `ProductionSystem.Blocked` weigh it by `ProductionSystem.AutoHaulScore`, whose finder counts only the output's item, not the carried
materials (narrower than the original's); the act-out (engine reading) carries the output, held or carried, to the storage when there is any, puts
carried input items in, fetches none, and, for the order, ends after the trip it is on once the order has left the queue.

## Planner

**Observed** (class `TaskPathfinder`: search `FUN_14050f800`, entry `FUN_14050fe10`, pick `FUN_140510650`, node expansion `FUN_14051bae0`, provider maps
`FUN_14060fe30`, "can run" `FUN_14060f940`). Meitou: [simulation](../simulation.md#planner).
- **isAtLocation for a point target** (`FUN_1405a2450`, **Verified**): arrived when the mover reports no path or a finished one (`FUN_14065edb0`), or when the flat squared distance is under 144 and |dy| under 20. A finished path counts before any distance test. Meitou (`AiSystem.GoToSpot`/`WalkOver`, `AiMind.ArrivedAt`): a walk the movement followed to its last point (`WalkEnd.Finished`, no fight or flight) counts as arrival at that spot while the walker stays within `AiMind.ArrivedDrift` 20 (X/Z) and `ArrivedRise` 20 (|dy|, the original's slack) of where it ended (engine: a lock round or job that walked it off ends the arrival, as does a fight that took it to the floor under the spot: #1446's resident trained one floor below its roof dummy); a walk with no path, blocked past the limit or stopped at a locked door, or one a fight or flight took, counts towards `MaxFailedWalks`; one another system stopped (a captive job's or round's stand) is neither, and is walked again (before, such a stop counted as arrival: #314's Slaver Boss stood in Sho-Battai's police station all day, **Observed** headless on the report's save). The vertical slack `FloorSlack` 6 is an engine choice (it tells floors apart).

- **Row fields** (builder `FUN_140319a60`, its disassembly read per registration; the two bools **Verified** against a second parse of the same
  calls). *Acts* (+0x134): the registration's first bool, cleared when an effect is set; rows with neither acts nor an effect: 104, 91, 89, 202, 14,
  59, 192, 17, 45, 187, 169, 42, 39, 203, 254. *Needs target* (+0x48), the second bool: 1, 29, 67, 82, 163, 121, 123, 290, 272, 87, 221, 152, 124,
  114, 242, 92, 247, 284, 115, 93, 94, 113, 91, 88, 72, 73, 77, 78, 140, 79, 162, 198, 80, 287, 200, 76, 201, 202, 185, 285, 186, 286, 81, 226, 95,
  213, 240, 225, 246, 68, 170, 2, 96, 71, 3, 25, 249, 60, 236, 244, 26, 241, 4, 262, 263, 266, 228, 227, 13, 146, 235, 101, 248, 165, 103, 129,
  159, 161, 12, 102, 164, 17, 45, 44, 253, 40, 31, 289, 166, 181, 182, 174, 30, 51, 119, 55, 5, 61, 97, 98, 258, 99, 106, 100, 134, 231, 220, 196,
  136, 137, 108, 112, 281, 110, 203. *Target finder* (+0x160): 122, 270, 189, 190, 152, 114, 242, 184, 115, 94, 113, 90, 84, 85, 195, 155, 197, 86,
  216, 125, 58, 250, 57, 237, 131, 259, 277, 279, 243, 8, 177, 212, 238, 19, 13, 34, 149, 222, 234, 101, 248, 188, 194, 218, 158, 283, 16, 41, 21,
  144, 32, 183, 260, 167, 173, 217, 245, 168, 15, 288, 143, 20, 38, 268, 157, 47, 37, 118, 214, 43, 255, 275, 24, 55, 153, 239, 105, 148, 106, 142,
  135, 139, 282, 230, 233, 232, 138, 137, 112, 281, 172, 211, 276, 204, 223, 273, 132. *Not a provider* (+0x40): 29, 186, 286, 226, 213, 240, 225, 246,
  263, 266, 228, 235, 44, 253, 5, 61, 97, 258. *Restricted* (+0x41): 122, 270, 140, 76, 202, 185, 285.
- **Providers**: six registries, one per category flag bit (1, 2, 4, 0x10, 0x20, 0x40), each map a state and its polarity to the rows of that category,
  not +0x40, whose list A holds it, in ascending task type (filled from the registry's map keyed by type, `FUN_14060fe30`, **Observed**). Which registry a character plans with is its AI's repertoire (`FUN_14060e840`, **Verified**: the mode flags +0x200 pick +0x2a8, checked in the order 4 'imprisoned', 0x40 'crippled', 0x10 'chained', 1 'human', 2 'platoon', else 'animal'); cage entry (`FUN_140330600`) sets 0x10 when the cage's functionality `restrains movement`, else 4; `FUN_14060e8c0` clears the bits again (rows only flagged 0x20 are dog play and animal attacks). The posture setter `FUN_1405c7e20` (**Verified**) sets 0x40 for posture 1 (staying low) and 2 (crippled) and clears it for 0, 3 and 4. Meitou: `Repertoire.Of` (imprisoned 4, 0x40 from `MedicalState.StayingLow` or `Crawling`, chained 0x10, human 1, else animal 0x20); the planner (`PlanContext.Category`) plans with the same `Repertoire.Of`, so a crippled or staying-low NPC plans with 0x40 (no stand-up row) and an animal NPC with 0x20. Starts ask `TaskStart.Eligible(world, cold, row)` = `TaskDataTable.Of(row).Category & repertoire != 0`.
- **Can run** (memoised per row, target and effect target): the first B entry that does not hold is reported unmet, false; else true without an effect;
  with one, the effect target (from the finder when asked), false without one; true when the effect holds, else the effect is reported unmet.
- **Search**: a node is (row, target hand, position), with value g = h = the row's desire when made; a node whose desire is not above 0 is a dead end
  (a root one fails the plan). A root without a finder that can run is the plan by itself. Otherwise, while open nodes remain, take the one with the
  **highest** g + h, then accept it when it equals a task already queued or repeats one of its ancestors (up to 50; rows 1 and 67 never count), or
  when it has no finder, acts and can run. Else expand it: children for the effect (target: the effect target its finder found) and for every B
  entry that does not hold (target: its own), one child per provider; a restricted provider (`+0x41`) only when the search flag (`+0x20` of the task system) is set or the acting character's faction is not the player's (**Verified**, `FUN_14051bae0`: the AI's vtable slot 1 `FUN_140506cd0` gives the character's faction, vfunc `0x58` `FUN_140594640`, and its `+0x250` must be null; so every NPC plan may use 122, 270, 140, 76, 202, 185, 285, the player's characters only a flagged search). The flag is the plan call's last argument (`FUN_14050f800` stores it): `FUN_140510920`, the first step of `chooseGoal`, plans the goal from the order queue (`+0x40`) with it set (**Observed**: that step is the orders source); the other sources and `FUN_1405104d0` pass 0. A needs-target provider only when a target is known (the node's hand not of type `0xb`, **Verified** `FUN_14051bae0`); a state without one gets a dead end
  (row 104 "null"). The children followed are those of the first unmet B entry in list order, else the effect's (**Verified**, `FUN_14051b630`: the first of
  the row's eleven B slots with a child group, else the effect's group). A child not yet seen gets
  g = min(its g, the node's g) and the node as parent; one already closed is accepted from there. A node repeated 4 times is reused, not made again.
- **Result**: the accepted node's chain up to the root (stopping at a queued task) is the plan. Its value is the least desire on it (from 10); above 0,
  every node that acts or has an effect becomes a task (factory) in a new queue, leaf first. A failed plan clears the queue unless the root keeps it.
- **Pick**: candidates are tried by key, highest first (a taken key is raised by 0.0001 until free, so a tie goes to the later-listed goal; **Verified**, `FUN_14050df10`; per tier the lists are scored in the order: the entries of that tier in a platoon blackboard map whose hand is unset or names the character (`FUN_140269240`), its role list (`FUN_14026b790`), then its own, which setupAI fills 14, 32, then the faction's and the race's `AI Goals`, `FUN_140510d60`, `FUN_140621b70`. So at equal scores `empire vault prison`'s Leader 260 ranks before 183, `Cannibals at home`' 135 before 138, and in the occupy lists 177 before 276, 276 before 273 and 273 before 243); the first whose plan has a value above 0 becomes current, a candidate whose plan fails has its
  target cleared and the next is tried.
- **Source order**: [Precedence](#precedence).

### Ditching

**Verified** (`FUN_14051bae0`, `FUN_14051c240`, `FUN_14060f940`, `FUN_140344510`, `FUN_1405974e0`). Rows 113, 114 (provider of state 82, room, for 92 / 247 / 284 / 244) and 242 share one finder (`FUN_1405a59a0`, row 114 through the stub `FUN_1405a70a0`): the nearest storage that takes a carried item (finder
text above). A node's effect is always followed (a child for each provider of the state, whether or not it already holds); so with a storage target, whatever its state 62 (slot 149 of its StorageBuilding cast, virtual `0x2f8`) answers,
the plan is `93 Filling machine -> 114` (93 is the only row listing `!62` in list A; B: 2, 67, `!169`, isAtLocation). Row 93 moves the carried items into the storage and ends the first update that moves nothing.
- **Candidates** (**Observed**, read in the decompile `FUN_1405a59a0`, per carried item `FUN_14059acd0`, town query `FUN_1408cbea0`, not traced): the buildings of the character's current town
  (else the nearest town in reach) in the spatial query with mask `0x4002436` (functions 1, 2, 4, 5, 10, 13, 26, one bit per function, [verified](buildings-production.md#npc-town-machines); 9 BF_SHOP is not in it),
  with a StorageBuilding cast (virtual `0x2f8`, null for a function 13 `UseableStuff`, **Verified**, [storage pick](buildings-production.md#hauling); its earlier
  pass asks vfunc `0x3b0`, the production cast, null for it too), other than the machine being served, owned by the character's faction (vfunc `0x58`; or, when `FUN_140856bc0` holds for the character, by a
  faction with the player flag `+0x250`), whose slot `0x4a0` takes the item; the nearest within the range mode's bound wins. Shop stock containers are mostly function 2 or 13 (**Verified**, base data:
  only the three Shop Counters are 9); a function 13 one is never a candidate, so when a shop's function 2 container (`Storage: Ore`) is one, a worker's ditched output joins that shop's stock.
Meitou: `PlanContext.Find` gives rows 113 / 114 / 242 a `Targets.Store` target (`TownDutySystem.DitchStore`: the nearest function 2 container fixture or player storage of its faction (or, with a player, that player's), in its town, that takes an item
of `ProductionSystem.Ditchable`), state 67 is true for it while the character carries such an item, and a plan whose first step is 93 or the walk to a
Store target sets `AiMind.DitchRequest`; `TownDutySystem` runs a `Ditch` errand (walk, put in, `Replan`); when the finder no longer finds a store (what the plan's look
found went in, the rest goes nowhere) the step fails and asks the original's replan (`AskReplan`), which drops the plan, so a full inventory starts no food run. A building shop's stock container is tested and filled as any
other; it holds the shop's goods, so the put-in items are for sale until the next restock clears them. So a worker of goal 189 whose inventory is full ditches before it empties the machine (92's B 82), and a
town food run (244) that finds no room ditches first (a2-039). Row 94's finder `FUN_14059d9b0` (loose items, then storages, then producers, per input; `FUN_14059d000`) is `FillSources.Find` with the `Fetch` errand, see [NPC town machines](buildings-production.md#npc-town-machines).

## Animals in beds

**Verified** (rows from the registry transcription above, repertoire choice `FUN_14060e840`; decompile of `FUN_140598c20`, `FUN_140998550`, `FUN_140599e90`): a character lying in a bed (Character `+0x2f8` 1) has state 83 `isInBed` and state 26 true. The only providers of `!83` are the three Task_GetOutOfBed rows (116, 208, 257), all registered 0x41 (human and crippled repertoires); the animal repertoire (0x20) has none. Every row an animal acts on needs `!83` or `isReadyForAction` (37): the walks 1, 29 and 67 list `!83`, 28 Standing lists it, and the attack 227 needs 37, whose provider 59 Get ready needs `!26`, whose provider 28 needs `!83`. So an animal in a bed (put there knocked out by the player's Put in Bed, then woken) can plan nothing that moves or fights: it lies on with no goal, does not fight back and is hit freely. The exploit of hitting a hostile animal in a bed is this planner dead end, kept as is (**Verified** by the tables, **Observed** in the original 1.0.65, [attack orders](#attack-orders-on-somebody-in-a-bed)). A human or crippled character with both legs intact plans 116 first and gets up to fight; a character missing a leg (`MedicalState.MissingLeg`: amputated or crushed without a prosthetic) does not leave a bed on its own (**Observed** in original Kenshi play video, an NPC, #3692). The tables let it leave for a walk: 116 is registered for the crippled repertoire and 29 Move order lists `!83`; what they do not ask is that it gets up to fight, as state 37 is true for a crippled character lying down (**Verified** by the tables and `FUN_140998550`). Meitou (engine choice): a player's own character missing a leg leaves the bed on an order other than to lie in it (`Repertoire.CanLeaveBed`, #4313). `Repertoire.StuckInBed` (animal repertoire or `MissingLeg`, in a bed that `CanLeaveBed` keeps it in) makes `TaskStart.Eligible` refuse every row but Idle and 52, `Repertoire.ProvidersOf` strip `!83` providers (used by both `TaskPlanner` and `ListTests`), `AiSystem.FightPick` score 0 and `AiSystem.Act` do nothing, and `BedSystem.GetUp` leave them in; the Fixes setting "Animals get out of bed to fight" lets an animal in danger out, and a player's animal on an order or once its wounds have healed (#3724, #3844) ([optional fixes](../optional-fixes.md#animals-never-leave-a-bed)).

### Attack orders on somebody in a bed

**Observed** (the original 1.0.65 through the Kenshi harness, one character, camp beds, three runs or more per case): state 7 `isTargetDown` counts a bed, yet an
Attack Target or Attack Unprovoked order does not leave by it. The fight state (CombatClass `+0x1f0`) of a character that is not fighting read 3, or 4 after an earlier attack order, never 9,
so slot 4 of 5 / 61 ([finished tests](#finished-tests)) does not hold, and the fight drops no target for lying in a bed ([combat](combat.md)).
- Awake animal (Beak Thing, Bonedog, Wild Bull): the order stays, the attacker walks up and its blows take health; the animal stays in the bed without a goal. Passive makes no
  difference. A quick right click on the hostile Beak Thing gives this order; the held menu on it lists only Loot and Pick Up.
- Awake person: the same, and the person gets out of the bed and fights.
- Knocked out in a bed: the order stays and the attacker swings, but no health is lost; the right click gives Loot instead (one run). Knocked out on the ground: the order leaves in the next frame.
- Awake person in a cage: the plan runs 110 Release from prison first, then the fight.

Meitou (`ListTests.OrderDone`): an order 5 / 61 on a conscious target that crawls or lies in a bed is not done. Still different: the order leaves on somebody knocked out in a bed or held
in a cage.

## Precedence

**Verified** (decompile: `AITaskSytem::chooseGoal` `FUN_140510ef0`, order step `checkOrders` `FUN_140510920`, job pass `FUN_14050e5b0`, tier pass `FUN_140510d60`,
update `FUN_140511130`, `Character::setupAI` `FUN_140621b70`; KenshiLib names **Observed**). How orders, jobs and goals take turns.

- **One AI for everyone** (**Verified**, `FUN_14062af50` from Character slot 111 `FUN_14062b210`): every character, of any faction, human or animal, gets an `AI`
  (`FUN_1406236d0`, Character `+0x650`), a `CharBody` task driver (`FUN_140621010`, `+0x648`) and, through `AI::create` `FUN_140622110`, an `AITaskSytem` at AI `+0x20`
  (constructor `FUN_14050db70` → `OrdersReceiver` `FUN_140507d20`). The constructor turns the jobs switch `+0x35` on, leaves the default task `+0x190` and the current goal
  null and asks a replan (`+0x1b0` = 1); `AI::AI` sets the manoeuvre mode `+0x2bc` to 2 ROAM_FAR. In the chooser and planner the faction (`+0x250`, the player's) is tested only by the
  order step's failure text (source 1), the implicit jobs ([perma-jobs](#perma-jobs)) and the restricted providers ([planner](#planner)); around them by `setupAI` (goals,
  below), the faction change (Character slot 20 `FUN_1405cbac0`, which empties the character's own goal lists and runs `setupAI` again) and the order giver's permanent
  branch ([order givers](#order-givers)).
- **When**: the chooser runs on every AI update (**Verified**, disassembly: `AI` update `FUN_1405112b0` calls `FUN_140511130` whenever the AI's `+0x10` is non-null, which at `14051114a` tests the
  replan request +0x1b0 and either way reaches the chooser call at `14051121f`). AI `+0x10` is the platoon (Character `+0x658` → `+0x78`; `FUN_140507070` reads its Blackboard
  at `+0xf8`, **Verified**), so a character without one runs no chooser. It still takes orders (the order giver `FUN_1405d20d0` and the push `FUN_140508380` have no
  platoon test): they wait in the deque unplanned, but for 147, whose insert sets the body task itself, and whose end the task-ended handling pops (slot 27 → `FUN_14050d920`).
  Nor does a carried, knocked-out or dead one: the character tick `FUN_1405d00b0` then runs only
  `FUN_14050c7c0` (`FUN_140859220` and AI slot 9, no chooser) instead of the AI update, while carried (`+0x3d4`) or unconscious or dead (`+0x5b9` / `+0x5bc`) and not able to get up (`FUN_140598c20`);
  a dead one skips the rest of the update, and Character slot 27 `FUN_1405c7c30` skips the task-ended (`+0x26c`) and failed (`+0x26d`) handling while down (**Verified**).
  Without a request it first runs the plan step `FUN_14050d970` and the pick keeps the running plan; with one it deletes the driver's task (CharBody slot 12 `FUN_1405c6770`)
  and clears `currentGoal` unless it commits and has not expired, so the order queue's front is planned again from scratch and an uncommitted goal is scored again; a plan
  survives only updates without a request.
- **Replan requests** (**Verified**): `+0x1b0` is written by the constructor (1), the plan search `FUN_14050fe10` (0 at its start), the frame step `FUN_14050f0b0` (1 every frame
  no task runs or no goal is current) and `AITaskSytem` vfunc 3 `FUN_140506cf0` (1 unless `+0x1b1`, which is set while the chooser runs; it also clears the goal unless it commits
  and has not expired, `FUN_14050cdc0`). Vfunc 3 is called by: an order added (`FUN_140508380`, twice when the queue became one entry), a job or second-list add (`FUN_1405086d0`), a front
  insert (`FUN_140507a90`, the stagger), second-list entries of a type removed (`FUN_140507090`), a move order updated in place (`FUN_140508990`), a plan ended with nothing queued
  (`FUN_14050d7d0`), the failed flag's handler (`FUN_14050d080`), a commit row with `+0x21` whose commitment passed (`FUN_14050f0b0`), `underMeleeAttack` (`FUN_140999f00`: the fight off, not
  getting up, and not moving with `FUN_140856bc0`, [combat](combat.md#fight-lifecycle-and-orders)), a hostile act or bolt (`FUN_140999d50`: the fight off, not getting up), sneak
  turned on while the goal is 16 (`FUN_1405ca9a0`) and, for a player-faction character only, standing order 3 sneak (`FUN_1405caa50`). The jobs switch (standing order 15,
  `FUN_140508210`) asks none: it sets `+0x35` and posts an interface event. Removing a job (`FUN_140507300`, Character `FUN_1405c9000`) or moving it in the list (`FUN_1405078a0`, `FUN_1405c8fc0`) asks none either, and turning sneak off asks none (`FUN_1405ca9a0`) (**Verified**). Meitou: sneak on through `Orders.SneakOn` (the toggle, the stealth knock-out's walk, a follower copying its leader). Meitou: [decision step](../simulation.md#decision-step) "Replan request".
- **The plan's lifecycle** (**Verified**, decompile): a goal's plan is kept and run task by task. Each frame (AI slot 3 `FUN_1405965b0` → `FUN_14050f0b0`) the 20 s
  unreachable marks (`+0x218`) count down, a replan is asked when no task runs or no goal is current, the next queued task starts when none runs, and the running task ends when
  its slot 4 says finished, its commitment (`+0x288`, set for committing rows by `FUN_14050d130`) has passed or it does not commit, its list A (`FUN_14060f570`) and its effect
  test (`FUN_14050c8e0`) hold; a commit row with `+0x21` whose commitment passed ends at once ([commitment](#desire-and-commitment)). The update's plan step (`FUN_14050d970`, on the update without a replan request) ends the
  running task (the driver's `+0x270` → `+0x68`) when: (a) slot 4, list A and the effect test hold (`FUN_140513f50`); (b) the mover is idle (vfunc 0x50) and `isAtLocation`
  is false: the target is marked unreachable for 20 s (`FUN_140796ed0`, the blackboard told) and a replan asked (`+0x26d`); (c) it is a walk row (1, 67, 82, 83, 120, 121, 163,
  199, 267) and the next queued task's row can already run; (d) the hours (the plan's tasks carry the goal's, `FUN_14050fe10`) are over, or (e) its own list B no longer holds
  (`FUN_14060f940`), both unless the row has `+0x16`. The hours are the Tasker's `+0x64` / `+0x68` against the clock's hour (`*DAT_1421303d0`), given by the task
  factory `FUN_14032ebd0`; the order adds (`FUN_1405086d0`, `FUN_140508380`, `FUN_140507a90`) pass 0 and 100, so an order is never out of its hours. The end
  (`FUN_14050d7d0`) first pops the order queue's front when it matches the running task (`FUN_140506b10`), so an order whose list B fails while its own row runs
  leaves the queue; while a provider step of its plan runs (a door closed before it is locked), the row's own list B is not asked. State 1 of an object target
  (`FUN_14059c6d0`) is true when it resolves to nothing, else by the distance to its position; so (**Observed**, from that reach test, the carried body being at its
  carrier) a lift order's 1 holds once the body is on the shoulder, and its list B (80, 27, !26, 1) does not end it after the attach.
  The order's own row starts when the last provider step of its plan ends, whatever its list B then (`FUN_14050d540` starts a row that acts without asking it, **Verified**),
  so an entry other than the one the plan provided that fails then ends it at the next plan step: by (e), the order popped, or by (b) when the mover is idle away
  from its target, the order planned again (the 20 s mark of (b), `FUN_140796ed0` → `+0x218`, is read only by the finders' target pick `FUN_14059e300`, **Verified**, so
  an order's own target is planned again at once). Meitou: `ListTests.OrderNeedsFail` on the running front order once the steps of its plan are over
  (`OrderEntry.RowRuns`: the entry its first step provides, `OrderEntry.Planned` recorded at the start, holds, `ListTests.StepsOver`; or list B held at the start): a list B entry
  `RowStates` evaluates fails (the walk's `isAtLocation` and a follow row's fight step left out); the task ends with `TaskEnd.Done` and the order leaves, as by (e) (Meitou's act-out walks to the
  target itself, so (b) has no counterpart). So a follow order whose target was threatened when it started, and goes down during that fight step, leaves once the fight is over (**Observed**, read from
  the plan step, not run: the follower ends the fight near the target). The end (`FUN_14050d7d0`) then starts the next queued task (`FUN_14050d540`: a row that acts starts; one that does not is
  skipped while `FUN_14060f0c0` holds, all of list A and a list A or an effect, else a replan is asked), else asks a replan and clears the goal unless it commits and has not
  expired. The pick (`FUN_140510650`) keeps a candidate that is the current goal (`FUN_140506c00`: same type, both hands) while a task runs, without planning it again; any other
  it plans (`FUN_14050fe10`): a plan installs its queue (`FUN_14050d2e0`) and the goal, a failed one resets that candidate's finder hand and the next is tried, and with none
  planned it returns 0 and the caller clears the map. The plan search starts the plan's first task itself (`FUN_14050d540`; a front that cannot start fails the plan): the driver's
  start (CharBody slot 3 `FUN_1405c6ec0`) keeps a running task of the same row on the same target (`FUN_140506b10`; a point task's place too) and deletes any other (slot 12), so
  a newly chosen goal takes over at once, a fight too (**Verified**, decompile). The
  scorer (`FUN_14050df10`) gives the current goal x1.25, the commitment floor 0.4 or cap 0.05 and, below 1 while the running task's slot 4 says not finished, x1.25 again, and
  drops a candidate that is not current (its finder hand reset first, [commitment](#desire-and-commitment)) when its fresh slot 4 and list A hold, or when it can run but neither acts nor has an effect. After the
  chooser the update clears `currentGoal` when no task runs. So a walk ends as it arrives (its list A, `isAtLocation`) and the next task or a new plan follows at once; an
  animal following its leader (141, list B with 59) stops when its leader goes into a building that keeps animals out (59's default false; read with the mover's destination
  inside the leader's building, **Observed**). A fight step still ends only by itself (nothing left, target down, give-up), when its row stops being runnable, or when its goal scores 0 and the pick plans another over it ([leaving a fight](combat.md#leaving-a-fight)).
  Meitou: [planner](../simulation.md#planner).
- **Goal end** (**Verified**, disassembly; fields from KenshiLib `AITaskSytem`: +0x1C0 `currentGoal`, +0x20C its priority, +0x280
  `currentGoalExpiryTime` in game hours):
  - the plan step tests the hours (start < end half-open, overnight otherwise) and whether the row can still run, unless the running task's row has +0x16 set
    (`FUN_14050d970` reads TaskData `+0x16` of the task, **Verified**; set only for rows 12, 102, 159 and 161 in `FUN_140319a60`);
  - the plan end (`FUN_14050d7d0`) clears the plan and asks for a replan, and keeps `currentGoal` while it commits and its expiry has not
    passed (`TimeOfDay::timeOfDayHasPassed`, `FUN_140791c20`: an unset time counts as passed);
  - the update clears `currentGoal` and its priority whenever no plan is left after the chooser, committed or not. So a committed goal
    ends with its hours: the chooser, committed at the goal's priority, stops before that tier (sources 2 and 5) and plans nothing.
  - The setter (`FUN_14050caf0`) sets the expiry to now only for a new committing goal; every set adds min + r x range, so setting the
    same goal again extends it. Row 153 registers 2, 8 and the commit flag (`FUN_140319a60`).
  - **Observed** (a local probe's state 0.5 hold, Rebirth, N = 1): 24 garrison sleepers on 153 (23 to 11) had no goal and no order from
    11:00 and lay on in bed to the hold's end at 11.6 h.
  - Why they lie on (**Verified**, decompile): the plan step ends row 98's task at the hours' end; none of `Task_UseBed`'s slots calls the bed
    leave (`FUN_14032e2f0` with 0, called only from `FUN_1402a2860`, `FUN_1405ced90` and `FUN_1407ad6c0`), so `+0x2f8` stays 1 (its slot 6
    `FUN_140347ba0` resets the mover and clears status `+0xb4`).
    A goal still committed stops the chooser at its tier, plans nothing and is cleared by the update; the next chooser with only 14 left takes
    the default 14 at key 1.0, whose list B (`!162 !157`) holds in a bed and whose row neither acts nor has an effect, so nothing needs `!83`
    and no Getting out of bed (116, 208, 257) is planned; then the mover reset (`FUN_14065fc70`), which writes only mover fields. So the sleeper
    stays in its bed with no goal until a goal that needs `!83` wins (Meitou `AiSystem.Act`, the same).
  - Rebirth's `Guard town shifts -base` (55117) gives its Squad role nothing from 11:00 to 12:00: bed 153 runs 23 to 11, static guard, patrol
    and turrets 12 to 22 (**Verified**, record dump). Its town guards still walking to bed at 11:00 (#959: back from a fight off town) stand
    where they are until 12:00, then walk to their posts (**Observed**, headless probe of the #959 save).
  - The base `Cage Warden` package (5221) gives its Squad roles bed 153 from 10 to 19 beside static guard 38 all day (**Verified**, record
    dump), so a slave shop's guards sleep through the day. **Observed** (Kenshi harness, the original on a save it wrote, Sho-Battai's Slaver
    Shop, 05:38 to 21:43): both Slaver Guards took 153 at 10:00 and lay in the shop's beds to 19:00, each up once for 38 for a few minutes when its
    commitment ran out, then stood at guard posts inside the shop (#1978).
- **Sources**, in order; the first whose pick has a plan above 0 runs:
  1. The front of the order queue (+0x40 deque, count +0x60): first popped when done (list A `FUN_14060f570`, the effect test `FUN_14050c8e0` and the Tasker's own
     finished test, slot 4, all hold) or its desire x finder (`FUN_14060fd80`) is 0 or less, at most one pop per update; then the new front alone is put in the emptied
     candidate map at key 1.0 and picked with the search flag ([planner](#planner)); a front that matches the running task (`FUN_140506b10`: type and target, the point
     for a row that needs a target and has none) is tested as that task. Since this step comes before the committed-mode stop, an order beats every goal, committed ones
     included, whenever it plans. The step is the same for every character (**Verified**, `FUN_140510920`): an order that fails to plan stays queued and the chooser goes on; its
     only faction test (`+0x250`) gates the failure text (vfunc 0x2d8), shown for a character of the player's faction that is not an animal (vfunc 0x248 null). The text is the
     line of the row's first list B entry that does not hold (`FUN_140610020`; each state's line is the fourth argument of its registration `FUN_140610170` in
     `FUN_140610250`, **Verified**: empty for 7 and 16, "It needs electricity." for 93, "My arm is messed up too badly to lift anything." for 80, Meitou
     `StateFailureLines`). Meitou (`ListTests.OrderBlocked`): an order whose first failing evaluated entry has no provider that leads to a step (the
     [planner](#planner)'s rules on the states `RowStates` evaluates, `ListTests.ProviderSearch`) waits so; one with a provider starts, its act-out doing the step (a follow order
     whose target is threatened fights the attacker first, then follows). States `RowStates` does not evaluate count as holding: their gates are the owners' checks
     (`IOrderOwner.CanRun`). So a crippled character's lock order on an open, broken door waits (73 Closing needs `!56`, whose only provider 95 Repairing is not in the
     crippled repertoire), where it started before.
     **A target that resolves to nothing** (**Verified**, the evaluators of `FUN_140610250`, each thunk followed in the exe): an order keeps its hand, which every reader
     looks up anew (`FUN_140284510`: a character in its platoon's list, then the dead characters' map, then the handle remap; an `UnloadedPlatoon`'s character is none).
     On such a hand 1 / 46 (`FUN_14059c6d0` with no object), 3, 42 and 57 hold; 2, 15, 16, 28 / 40 / 41 (`FUN_1405a3080`), 51, 52, 54, 56, 70, 71, 73, 78, 93, 113,
     114, 128 and 140 do not; 7 holds unless the character's platoon is found, not declared dead (`+0x1f0`) and its byte `+0x100` set (`FUN_140792890`,
     `FUN_1407ac7b0`; `FUN_1407a5be0` refreshes the byte while the platoon is active); the desires of 25, 60 and 249 are 0 (`FUN_14099e0a0`, `FUN_14099df10`,
     `FUN_14099dc40`). So at the front, not running, 25, 60 and 249 pop by desire, and list A holds for 3, 73, 76, 78, 140, 285 (`!54`), 95 (`!56 !71`), 185, 186, 201
     (`!114`), 99 / 108 once nothing is carried, and 5 / 61 when 7 holds (the pop also needs slot 4 and the effect test). **Observed** (the planner's rules on these
     values): these fail to plan and stay queued: 31 / 289 when 7 holds (`!7`, none provides it), 164 (28, whose provider 40 needs `!7`), 87, 97, 258 and 99 / 108 while
     carrying (73, none provides it), 77 (70, none). A running one ends and pops when its list B fails so (the plan step). Meitou (`ListTests.BlockedOnGone`,
     `RowStates.Gone`): a front its owner finds gone (`IOrderOwner.CanRun`) whose target character or site is not in the world stays blocked where
     `ListTests.OrderBlocked` fails on these states (7 holds for every character not in the world, its platoon not asked); the rest leave the queue.
  2. Committed mode (**Verified**: the update `FUN_140511130` works it out and passes it to the chooser: a current goal with the commit flag `+0x20`, `+0x26d` clear and its
     expiry `+0x280` not passed; the chooser turns it off without a current goal) with the running goal's priority (+0x20c) above 2: stop, the goal keeps its plan.
  3. The entries of a second list (+0x70, count +0x78, emptied with the queue by `FUN_1405074a0`) become candidates, scored by `FUN_14050df10`. It is not the one-shot order
     list: one-shot orders go to the deque. **What fills it** (**Verified**, the add function `FUN_1405086d0` and its callers): an entry added without the permanent flag, or
     with it when its TaskData row has kind +4 = 0. Without the flag only the queue loader `FUN_1405092d0` adds (a player-faction character's saved queue,
     [save](../formats/save.md#order-queue)); with it the perma-job loader `FUN_140508e10`, the permanent order path `FUN_1405c8da0` and the enslaving paths `FUN_14032e0d0`,
     `FUN_14032e590` and `FUN_14035aa20` (job 187, a perma-job and never in it). Who gives what: [order givers](#order-givers).
     The chooser empties the candidate map and scores this list into it (`FUN_140510ef0`, **Verified**). With a job list (count +0x90), the **urgent job pass** adds the
     candidates of Obedient Slave 187 (slave state 1, not sneaking: the owner platoon's Slave goals, [Obedient Slave](#slave-work-shout-and-capture)) and the kind-2 jobs (turret guard 234) while the AI's sensed-enemy count +0xbc is non-zero, and picks
     among them and this list's candidates; when that pick plans nothing, the candidates are cleared, this list's with them. With no jobs there is no pick here: the tier
     pass (`FUN_140510d60`) adds to the map without emptying it, so this list's candidates compete in the priority-3 pick of step 4.
     **Scoring** (`FUN_14050df10`, **Verified**): an entry that is not the current goal is left out on the update its task class's finished test (slot 4), its list A and its effect all hold; the test is made again on every update and nothing marks the entry, so one whose test turns false again (a move order 29 the character was pushed off) is a candidate again. The current goal's entry skips the test and scores x1.25 (x1.25 again below 1 while its task is unfinished). An entry's score (`FUN_14060fd80`) is its row's desire on the entry's own hand, times, while above 0 (`DAT_141681b38` = 0.0) and the row has a finder (`+0x128`), the finder's value (goal 58's reads 1 with a patient: [Medic jobs](#medic-jobs)); the finder is handed the entry's hand and writes its pick into a scratch hand that is dropped, so the entry's hand is not changed. A finder row is acted out by its plan, whose provider of the effect runs on the finder's pick (58: 25 First aid on the patient found; 238: the forage loot of the body found; **Observed**, planner rules). Meitou: `DecisionSystem.LookSecond` tests every entry again (`ListTests.OrderDone`), an entry whose task has had an update with that instance's slot 4 (`OrderEntry.Ran`: a `Task_Move` stays finished, so a loaded move order whose walk reached its point is not started again); such an entry that does not run is tested only on an asked look, not on Meitou's periodic turn (engine: the original's scorer runs only at a replan; the turn look on a job's walk saw the walker off the order's point and sent it back, over and over, **Observed** on a player save); `OrderEntry.Spent` (scores 0 until the list is cleared) marks only an entry of a row with no TaskData row whose task ended done, and any entry whose start left nothing running (engine choice: a body order whose list A still holds would otherwise win every look).
     **Loaded entries** (`FUN_1405092d0`, ATS slot 2, **Verified**): the perma-jobs first (`FUN_140508e10`), then, for a player-faction character only, each saved `tjob<i>` / `tjobT` / `tjobP` through the add function without the permanent flag, so the row's job remap applies before the entry goes in this list ([perma-jobs](#perma-jobs): 25 → 58, 26 → 238 whatever its target, 5 → 16, 60 → 57; 87 stays 87, 29 has no remap) and the add's replan request follows each.
     The rest order is 258 (a bed's default order, Building `FUN_140299230` for function 6 and 25; the writer `FUN_1405090b0` saves the entry's TaskData type
     `+0x44`), which has no job kind, so it loads as a second-list 258 (**Verified**): desire 1 (slot 19), no finder, an empty list A. So (read from the scorer's rules,
     not run) it never leaves the list and the character goes back to the bed the handle names after whatever outscored it, until an order with clear or a knock-out
     empties the list. The 98, 175 and 261 → 153 remap does not meet a loaded order (**Observed**: those rows are plan steps, no giver read queues them, no save holds them). Meitou (`OrderSave.LoadedRow`, after its own reading of an older Meitou container order as 26) takes the remap of each row (`PermaJobs.Remapped`) and keeps an entry of a finder row whatever its hand names; each remapped row is scored as the original's, its desire x its finder's value (`OrderDesire`), and started on its finder's pick by the provider of its effect: 58, 57 and 250 (`FirstAidSystem.JobEntryScore` / `JobEntryCheck` / `StartJobEntry`: `FUN_140998410` x the medic finder with flag 0 or 1, or the splint finder's weight; 25, 60 or 249 on the patient), 238 (`CarrySystem`, `ForageEntryScore`: posture desire x `FUN_1408ce3a0`'s 1.0 or 0; the forage loot), 16 (`AggroSystem.AttackEntryScore`: the desire of `scoreAttackEnemies` x 1 with an enemy taken; 4 Attacking on it), 125 (`ConstructionSystem.EngineerEntryScore`: desire 1, row 125's stub jumping through the AI vtable at `+0x98`, **Verified** in the exe bytes, x the engineer finder's score; row 2 Building on its site within the job range). 136 loads as 137, which has no entry form in Meitou (its corpse chain), so it is dropped. 146 is not remapped: 234's player-faction desire and its unused-turret finder (`BuildingFinderTurrets_Unused`, `FUN_1408ccfa0`) have no entry form in Meitou, so a saved 146 loads as the order of its own row (the original's loaded 234 of a player character scores 0 unless a 146 is queued, it has a 234 job or Ranged is on). A saved 258 loads as Meitou's own sleep order 98, scored and tested as 258 (`OrderDesire` 1, `ListTests.OrderDone` reads 258's empty list A), so it stays
     and goes back to its bed as the original's does. A taken bed fails 258's list B state 73 `machineHasFreeOperatorSlot` (`FUN_140598de0`: the bed's slot 158 "free for X", [locks](locks.md#beds)), which no row provides, so the plan fails and the entry waits, not started, until the bed is free; one that runs ends when another takes the bed (the plan step's list B test). (**Verified**, decompile; the hand slot 158 is asked with, AI `+0x300` through `FUN_1405c6ae0`, read as the character's own, **Observed**; the failed plan read from the planner's rules, **Observed**). Meitou: `RowStates` evaluates 73 for a bed target (free, or the character lies in it), so the order step and the second list read it as for any order: a Sleep or named Put in Bed order on a taken bed stays queued.
  4. Priority-3 goals: the squad's (blackboard, `FUN_140269240` / `FUN_14026b790`) and the character's own (+0xa0 + 0x18 x priority), one pick. The squad's are the
     Blackboard's requests of the tier (subject none or itself) and the role list of the character's member type (`+0x25c`, set by `FUN_1406215c0`: 0 Squad, 1 Squad2,
     2 Leader, 4 Slave), the Leader list for its platoon's leader (`FUN_140792b90`); the requests are cleared at the chooser's start and after a failed tier
     (`FUN_140514100`) (**Verified**, `FUN_140510ef0`, `FUN_140510d60`). There is no campaign or faction branch: a campaign squad's members read its running package's lists.
  5. Committed with the running priority above 1: stop. Else **every job** in list order, then the implicit jobs ([Perma-jobs](#perma-jobs)).
  6. Priority-2 goals; committed with the running priority above 0: stop; priority-1 goals; the default task (+0x190, at key 1.0); else the mover reset (vfunc 0x98 of the movement object at Character `+0x640`, `FUN_14065fc70`). The default task (**Verified**:
     setter `OrdersReceiver` vfunc 4 `FUN_14050c030`, a fresh 14 Idleness with no target when given none) is reset by every order on `FUN_1405d20d0`'s queue path (not by its
     permanent-job branch), by the move order `FUN_1405d22b0` and by
     standing orders 8 / 9, by the AI's manoeuvre mode (+0x2bc): `FUN_140599970` (a point: the order's) and `FUN_1405966a0` (a target) make it 30 Holding position for HOLD_GROUND (0; no 1.0.68 input sets it: the setter `FUN_140596680` is reached only from standing orders 8 and 9, **Verified**),
     31 Staying close for STAY_CLOSE (1), and idleness for ROAM_FAR (2, the default). The Hold toggle (standing order 12) does not touch it. Nothing else writes it: the
     constructor leaves it null and neither spawning nor `setupAI` sets it, and while it is null the pick skips its slot (`FUN_140510650` needs a candidate) and the mover
     reset follows. 31 and 30 are made at priority 2, weight 1.0, with the AI's repertoire (none outside it), on the order's point or target: 31 is `Task_Follow`
     (factory `FUN_14032ebd0`, case 0x1f), whose update (slot 2 `FUN_14033b350`) returns at once without a target, so NEAR's 31 at a point stands; 30 is `Task_Blank` with the effect
     isAtLocation, so it walks back to the point and stands. FAR and NEAR first reset it to 14 (`FUN_140596680`, vfunc 4 with none). The two setters (**Verified**): `FUN_140599970` (`setCenterOfMovement`) writes the centre `+0x2c0` = the point, clears the centre target `+0x2d8` and makes 31 / 30 on the point (14 for ROAM_FAR); `FUN_1405966a0` writes the centre target = the hand and makes 31 / 30 on it, the centre point unchanged. Callers: addOrder's queue path and Character slot 98 (`FUN_1405c9130`) the order's point; standing order 9 (NEAR) the character's position; standing order 8 (FAR) the target setter with no hand; the move order (Character slot 99, `FUN_1405d22b0`) the target setter when given an object with a handle, else the point. The PlayerInterface order dispatch `FUN_1407f9e20` passes its target object (its fourth argument) to slot 99 for order 29. So under STAY_CLOSE a move given with an object leaves a 31 on that object: `Task_Follow` with a target. Neither is reachable from the game's own input (**Verified**): no GUI handler sends standing order 8 or 9 (the orders panel's toggles send 3, 4, 11 to 15 and 17 through `FUN_1407f3880`, the speed arrows 0, 1, 2 and 16, `FUN_140722500`), so a player character stays ROAM_FAR and only a mod sets STAY_CLOSE; and the right click passes its object with order 29 only for a building (`FUN_1407fc6e0` gives the object's quick verb, a building's `FUN_14057bc40` = 29). **Observed** (harness, every frame of the mover's default task, centre of movement and its target): a quick right click on a squad mate, the player's animal or a neutral NPC gives nothing; held, it opens the menu (squad mate: Trade, Follow, Bodyguard, Pick Up; neutral: Follow, Bodyguard, Attack Unprovoked), and Follow queues 31 on the character with the centre set to the origin (the menu passes no point); the moves the right button gave near a character had a point and no centre target, as did the ground beside one; with NEAR forced by the harness a ground move made the default task 31 with no target. Meitou: `PlayerOrders.SetCentre` (every queued order's point, a character's position for an order on one), `TrackOrderPoints` (a ground move's goal); Meitou's move command carries no object, so no default task has a target. Neither the mode nor the slot is
     saved: the character loader `FUN_140627b30` reads the AI record through `AITaskSytem` slot 2 (`FUN_1405092d0`) only, `FUN_140626f50` replays the standing
     orders 11, 12, 13, 14, 15 and 17 only, and `AI::AI` sets ROAM_FAR, so a loaded character is ROAM_FAR with an empty slot until its next order; an NPC is always
     ROAM_FAR (`FUN_1405caa50` returns at the top for a non-player faction). **Observed** (planner rules above): a default 14 that can run plans no task (14 neither
     acts nor has an effect); with a weapon drawn its plan is 7 Sheathing weapon, the only provider of `!157`.
- **Goals of a character** (`setupAI`): everyone 14 Idleness (priority 1, weight 0.1) and 32 Self preservation (priority 3, weight 1, target itself). The scorer drops the own 14 while its list B `!162 !157` holds (it neither acts nor has an effect); armed it is a tier-1 candidate whose plan is 7 Sheathing weapon (**Observed**, planner rules). Prone at posture 1 (staying low) or 2 (crawling) it plans nothing (**Verified**: the posture setter `FUN_1405c7e20` sets the AI's crippled bit 0x40 for those two, `FUN_14060e840` then plans from the crippled registry, and the only row with `!162` in list A, 65 Getting up, is registered 0x25 without it), so an idle character, a player's included, stays low or crawls on; sneaking itself is posture 0. At posture 3 (playing dead) the bit is clear and 65 is a provider, but 65's desire (`FUN_140598c80`, **Verified**) is 0 at any posture other than 0 unless the character is getting up (`+0x278`), so the planner never makes it and a 14 playing dead plans nothing either; `Task_GetUp` started at posture > 0 ends by setting posture 1, never 0 (`FUN_140334a20`: vfunc `0x370` with its `+0x78` flag, set at the start from posture > 0, `FUN_14033ca10`, **Verified**). Meitou (`TierRungs.AddOwnLists`, `AiSystem.Idle`, the same goal as the default task, so a tier-1 pick of it ends the ladder and the default is not tried again): a player-faction mind acts the sheathing out (`AiSystem.StepsBeforeIdle`); a prone 14 plans nothing (`Repertoire.Of`, `TaskDataTable.Providers`), and a character playing dead is out cold to the chooser (`MedicalState.PlayingDead`, `AiSystem.ChooserRuns`), so 65 is never planned. A player-faction character
  (its faction's +0x250 set, `FUN_1407916d0`) also 243 Getting food (priority 3, weight 0.5) unless it has it; a player-faction animal also its race's `AI Goals` and 259 Picking
  up food (priority 3, 0.5), and loses 230. A character of another faction gets its race's `AI Goals`. Before that branch, any character whose platoon AI object (`FUN_140791ba0`: Character +0x658,
  +0x78, +0xf8) has +0x210 null gets its FACTION record's `AI Goals` (**Verified**, code; +0x210 read as the AI contract slot, null for an ordinary squad, **Observed**). The player faction
  (`204 Nameless`, the only base FACTION with the list) lists 15 Protect allies (AI_TASK 957, classification 3: priority 3, weight 1), so a player character holds goal 15
  (a mod may move it into the faction's `AI fallback` package, whose role lists the player's characters weigh too: [ai](ai.md#other-records-that-touch-the-ai)).
  A list's type already held keeps its place and takes the later list's weight (the adder `FUN_140507950`, **Verified**). Meitou (`AiDatabase.OwnGoals`, `AiMind.RaceGoals`):
  an NPC's faction list while its blackboard runs no contract as the mind is made, then its race's (setupAI's order, `FUN_140621b70`). Hold adds 16 at priority 3; AI packages add theirs ([AI](../simulation.md#ai)). A player-faction
  character gets the same lists in Meitou (`AiSystem.PlayerOwnGoals`). `FUN_1405c9020` (asks a replan with the player-faction flag, then adds a priority-3, weight-1 own goal through
  `FUN_140507950`) is dead code: its only reference is an unreferenced thunk (`0x14000588a`; the other hit is `.pdata`), and Hold's case 0xc does not call it (**Verified**,
  disassembly cross-references). Priorities
  (`taskPriority`): 1 fluff, 2 non-urgent, 3 urgent, 4 obedience; orders are queued at 3.
- **So, for a player character**: an order beats everything, Self preservation included (an ordered medic keeps treating while hit; each landed blow staggers it and the order
  is planned again, [combat](combat.md#fight-lifecycle-and-orders)). Self preservation (while an attacker is within 181.7), Getting food and Hold's attack on sight beat every
  job but the urgent ones (a turret's row refuses a threat within 40 anyway). An order or job can still fight by its own rows: 31 Staying close and 289 need `!16` and 45
  Bodyguard `!16, !39` (16 / 39: the followed character's / its own +0x2b0, a threat within 40, `FUN_14059de10`), which 13 Attacking attackers of provides on the row's target,
  so a follower fights whoever threatens its leader (**Verified**, decompile): `Task_Follow`'s update (`FUN_14033b350`) starts no fight and the melee alert (`FUN_140999f00`)
  and the shot handler replan only the attacked character; the plan step (`FUN_14050d970`) ends a running follow whose list B fails and asks a replan (`FUN_14050d7d0`), and
  the job pass (`FUN_14050e5b0`) skips 45 while its list B holds (it neither acts nor has an effect) and otherwise plans it, else 31; the planner gives an unmet list-B entry's
  providers the node's own target (`FUN_14051bae0`), so 13 runs on the followed character (finder `AI::findAttackerOf`, its attacker within 150) and the row comes after it
  (the plan's order, **Observed**, [planner](#planner)). Row 4's desire (`FUN_1405a4260`) is 0 with no working arm, against a caged target, on Hold for a target the post test
  refuses, or crippled with no threat within 40 of itself for an NPC neither of the player's faction nor `unique` (0.0001 on Block or Hold, else 0.1), so such a plan fails; a
  squad not intact halves it; it reads neither Passive nor sneaking (15's zeros). 45 from the player is always a job (`FUN_1407fa650` adds 0x2d as one). A job higher in the list takes
  over at the next choice; the implicit jobs come after the list, Idleness last. Passive leaves
  Self preservation alone; the Jobs switch only gates the job passes. A fight is a task (4 `Task_MeleeAttack`) in a goal's or an order's plan; `CombatClassAI` steers it and
  chooses nothing; the fight ends with the task.
- **A follow order ends by its list B** (**Verified**, the original 1.0.65 through the Kenshi harness, `AITaskSytem` read with `kh peek`: deque count `+0x60`,
  running task `+0x270`→`+0x68`, `currentGoal` `+0x1c0`, the character's `+0x2b0`): Molly ordered to Follow Metaru (deque 1, front and running 31); Metaru
  ordered to attack a Dust Bandit; the frame Metaru's `+0x2b0` turned 1 while Molly's stayed 0, Molly's deque was empty and her replan asked, then she took
  15 Protect allies and fought; she did not follow again. Knocking out the followed character (Re_Dev damage) emptied the follower's deque the same way.
  Both match the plan step's (e) (`FUN_14050d970` → `FUN_14050d7d0`, which pops the front matching the running task and says nothing).
  An attack on the follower alone does not end it (**Verified**, same harness, `kh track`: four of a ten-man squad on open desert ordered to
  Follow its leader, a spawned Dust Bandit squad provoked through its dialogue): a follower with 1 to 3 threats on its own list, taking hits,
  kept goal 31 and front 31/1 for about 9 s while the leader's list was empty, and for 3 s more after the leader's filled; then every
  follower's deque emptied at once and it took 32 Self preservation or 15 Protect allies. Meitou fix (Fixes page `Followers fight back`, on by
  default, `World.FollowerDefenceFix`, `Ai.FollowerSelfDefence`): a player character's running follow order also ends when the follower's own
  `+0x2b0` is set, so it fights by 32 as when its leader is attacked (#2062).
- **Threat tests of order rows** (**Verified** against the transcribed registry `TaskDataTable`, list B read row by row): of the player's order rows only 146 Turret gunner tests a
  threat (`!158`, its own +0x2b0; no row provides it, so the plan fails while a melee attacker is within 40 and the order waits in the queue). 225 / 246 lift, 2 Building, 95 Repairing,
  96 Demolishing, 87 Operating, 97 Training, 124 Hauling, 150 Prospecting, 25 / 249 First aid / Splinting, 26 Looting, 69 Putting down, 98 Sleeping, 76 / 201 Lockpicking, 108, 110,
  107, 5 / 61 attacks and 29 Move order list none of 158, 159, 16, 39; Rest (54) has no TaskData row. 31 needs `!16` and 45 `!16 !39`, which 13 provides, so they fight instead of failing.
  The providers a plan adds before these rows were not checked for threat states.
- **Meitou**: the player's characters are decided by one step in this order ([decision step](../simulation.md#decision-step)): source 1 the order queue
  ([simulation](../simulation.md#order-queue); one that cannot run stays queued with its text and the step goes on; a turret gunner's 146 ends under a melee threat and is taken up again
  once it is gone), step 2 has no source (the committed stop, `TierRungs.Begin`; of a player's goals only 35 Running away commits), step 3 the urgent jobs (234 while an enemy is sensed; 187 Obedient Slave of an enslaved player character: its master squad's Slave goals 171, 189 / 190, 172, 41, 143, 35, 14, [Obedient Slave](#slave-work-shout-and-capture)), step 4
  picks among 32 Self preservation, 243 Getting food, a player animal's priority-3 race goals (277-279), 259 Picking up food, Hold's 16 and 15 Protect allies (joining a mate's or
  an ally's fight; 243 and the race goals are the AI's own-list goals, acted out as an NPC's: 243 by `TownGoals`, 277-279 and 259 by `CaptiveGoals`;
  fights by the combat system), step 5 every job in list order through its system's contributor (the switch and the repertoire first), then the implicit jobs, step 6 the priority-2 race goals 233 and 232 and
  the default task (a player character's routine: it stands; by the manoeuvre mode 14 Idleness, 31 Staying close or 30 Holding position, see step 6 above; the scorer drops a scored 14). A task that ends leaves its character idle for the step to
  re-decide (the original re-plans; nothing resumes). A follow order running its row ends when the followed character is attacked or goes down, as the original's (**Verified** below); follow and bodyguard
  jobs, and a follow order given while its target is already threatened, fight by their rows' plans (`FollowDefence`): the job's contributor or the order's owner starts 13 on the
  followed character's attacker when the row's first unmet list-B entry is 16 (for 45 also 39), as a step of the row, and they follow again when the fight ends; a running follow
  whose list B fails makes the step due at once (`FollowDefence.Due`). The step runs on the replan triggers above plus an engine re-ask at the think turn (`ThinkEveryTicks`) of a character
  idle, on a job's task or on a running order, standing in for the original's AI update, which runs the chooser on every call (`FUN_140511130` from `FUN_1405112b0`, **Verified**: the replan request only drops the current goal first), so a higher job takes over a running one at the next turn; not a job's fetch walk (a corpse's lift, a haul's walk to its loose item; `JobSource.OnTrip`), which only a replan, a higher step or its own end stops (engine: a haul that came within reach on the way took over a corpse fetch, over and over, **Observed** on a player save). Goal 15 is
  the faction list's own goal on tier 3 (below).
- **15 Protect allies for a player character** (**Verified**: desire `FUN_140599b90`, finder `FUN_14099ca10`, falloff `FUN_1409b2380`, constants from the exe): desire 0 when Passive or
  sneaking outside a fight; else the finder's best sensed ally (seen or heard, tagged ally) by its fight threat (`FUN_14099a190`, [combat goals](#combat-goals)) x clamp((1000 - d^2) / 990, 0.1, 1)
  (d the distance to that ally; the argument of `FUN_1409b2380` is the squared distance, **Verified**: 1 within 3.2 units, 0.1 from 30; no other distance limit), an ally of another
  faction only with Help Allies and then squared; x0.5 while carrying (`DAT_14167e8d8`). The falloff and the Help Allies test sit in the finder's branch for a looker of the player's faction
  (`+0x250`), so an NPC looker has neither. Its plan is 13 Attacking attackers of (attackers that reach the ally: within 150, a shooter within its gun's range; scored with the target score's clamp flag 0, `FUN_14099c3b0` → `FUN_14059e300`, **Verified**, so the player's 400 limit does not apply and a mate is helped from as far as it is sensed: #1699, a miner 430 away). Being above 0, it beats every job (step 5)
  whenever 13 finds an attacker, and loses to 32 Self preservation (1 or 0.7) when the character is attacked itself.
  **Meitou**: the NPC's goal, one implementation (the Nameless faction's `AI Goals` entry, `AiSystem.PlayerOwnGoals`, on the rungs by `Ladder.OnRungs`): desire `AiSystem.ProtectGoalDesire`, finder
  `ProtectScan` / `ScanAllies` with `PlayerFactionWeigh` for a player-faction looker, plan `ProtectPick`, acted out as an NPC's (`ActChosen` → `AskFight` → `SendFights`, a defence on row 13; over a job's task
  `ActOverTask`, which leaves the job first for a pick beyond 50 m, [leaving a fight](combat.md#leaving-a-fight)). The aggro system's senses stand in for the sensed map (entries tagged ALLY, not KO or imprisoned, seen or heard at the last look), the fight
  threat is `CombatSystem.FightThreat` (so an attacked ally that fights nobody counts), Passive gives the desire 0 in a fight too, the slave gate is asked once for the first slave met (the finder latches it), the best ally is the first in slot order on a tie,
  the result is capped at 1.2, the plan is `CombatSystem.BestAttackerOf` for the ally, and a character on Hold also needs `Orders.HoldPost` (engine). The NPC's engine gates apply: no working fighter,
  crawling, a turret's gunner or one Self preservation runs with wants none. In its own fight the goal is kept while the finder values an ally above 0 (`AiSystem.FightFactor`). The chooser weighs it at
  the think turn or at any replan; an order keeps it out. **Observed** (offscreen sandbox): a player character in a squad of its own 45 to 55 units away joins
  an ally's fight when nothing else wants it (run with the threat taken as 1). The second zero of `FUN_140599b90` is Passive (the byte `+0x12c` of the character's `+0x450` object, standing order 13; **Observed** that it is the same object as Hold's `+0x12b`). The old engine join (squad mates within 250 at a fixed 0.6) is gone.
- **The medic jobs' own threat tests** (**Verified** against `TaskDataTable`, lists read row by row): 58 Medic and 250 Splint Rigging have no list B; their treatment rows 25 First aid and
  249 Splinting need `38 23 !140 42 46 !157` / `38 151 !140 42 46 !157` (an arm, a kit, the target not swimming, standing still, at the target, weapon away): no threat state. Only 57
  Robotics needs `!39` (its own melee threat within 40), which 13 provides, so a robotics job under a threat within 40 plans a fight, as 45 does. The desire `FUN_140998410` drops to
  0.01 / 0.05 near enemies but stays above 0. So a medic job yields mid-fight only to step 4: Self preservation against its own attacker, 15 for a fighting ally.
- **A blow aimed at another** (a technique's extra hits in its zone) puts the hitter on no threats list: Self preservation's desire (`FUN_140599d20`) reads the senses' threats
  (AI +0x80 / +0x88 = SensoryData +0x58 / +0x60: characters whose intended target is the looker, positive aggression, within 181.7) and the +0x2b0 flag built from them. The take-hit
  (`FUN_1404394f0`) makes the hitter an enemy all the same (**Verified**): the victim's squad tags it TEMP ENEMY (`FUN_1406744a0`, 4) whatever the blow's outcome, and a landed blow on a victim
  whose fight is off sends `underMeleeAttack` (`FUN_140999f00`, its last flag clear), which puts the hitter on the victim's engaged list (`FUN_140666e20`) and replans. So the medic desire
  drops as near any enemy and the attack goals see one: a victim with 16 attacks the hitter, and 15 of an ally counts it on the victim's engaged list. A victim with neither goal to use (a lone
  traveller of `Wandering from town to town`: 15, 58 and 39) goes back to its first aid until the hitter aims at it (32, above).
  Meitou: `CombatSystem.ApplyBlow` (the tag; not in a sparring match, nor for a hit a mod's filter cancelled: engine choices) and `CombatSystem.BlowConsequences` (the list and the replan).

### Order givers

**Verified** (decompile; flags read from the disassembly where the decompile drops stack arguments; a grep of the whole decompile, thunks included, finds no
other caller of `FUN_1405d20d0`, `FUN_140508380`, `FUN_140507cd0` / `FUN_140507a90`, `FUN_1405086d0` or `FUN_1405c8da0`). No path tests the receiver's faction
except where said.

- **Push** `FUN_140508380(receiver, type, target, point, clear, permanent)`: with clear, `FUN_1405074a0` empties the order queue and the second list and force-clears the
  current goal (the job list is kept). Then a permanent order whose row has a job kind (`+4`) goes to the job list with the [job add](#perma-jobs)'s remap and duplicate
  test; any other is refused when it has a zero point and an equal entry (type, target, point; `FUN_14050be30`) is queued, else appended at the back. Then a replan.
- **General giver** `FUN_1405d20d0(character, building, type, target, permanent, clear, point)`: (a) a permanent order of a player-faction character whose repertoire
  has the type and whose row has a job kind goes to `FUN_1405c8da0` (with clear: `FUN_1405074a0`, `FUN_140507530`, the [immediate update](#immediate-update); then the job
  add; 45 and 31 also run the circle break `FUN_1405c8c10`). (b) Else the check `FUN_1405d1940` may refuse it (below). (c) With clear: `FUN_1405074a0`, `FUN_140507530` and
  the immediate update. (d) `FUN_140791df0` stores where the order leads (Character `+0x428`..`+0x440`: the building given, else the target's building, else the point's
  gate code), the push, and the default task reset `FUN_140599970` ([precedence](#precedence) source 6).
- **Check** `FUN_1405d1940` (returns 1 = refused, the line said by the character, vfunc `0x2d8`): 4, 5, 16, 21 with no usable arm, 262 / 263 with both `+0x5be` / `+0x5bd`
  clear: "My arm is broken!"; 68, 105, 148, 170, 213, 225 when byte `+0x166` of the `+0x650` → `+0x318` object is 0: "I can't carry anyone with this arm."; 2 on a target
  whose materials test fails: "I don't have any building materials."; 25, 58 without a medkit (item kind 1) in the inventory or backpack: "I don't have a medkit."; 249,
  250 without a kind-2 item: "I don't have a splint kit."; 57, 60 without a kind-0xc item: "I don't have a repair kit."; 12 for a `dumb` character ("{1} can't talk to
  people" in the message log); 150 inside a building ("I need to go outside to do this.") or off solid ground ("I need to be stood on solid ground."); 31 silently on
  itself (else the circle break, and the platoon AI's `+0x260` = 1 when both share a platoon); 28 and 65 at posture 1 first clear the repertoire bit 0x40
  (`FUN_14060e8c0`). Every other type passes. **Verified** in 1.0.65 with the Kenshi harness (one to four people in the open, a walk to a character under way,
  then the order; 5 runs each): 25 and 58 without a medkit, 249 without a splint kit, 60 without a repair kit, 5 with both arms out, 225 and the Rescue
  button (148) with the left arm out leave the running 29 as it is, with the moves queued behind it, and the walk goes on; of four people ordered 249 only the one
  with the splint kit takes it. With the kit, one arm for 5, or the left arm for 225 the order replaces the queue. Meitou: `OrderRefusal`, asked first by `PlayerOrders.Give`
  for the arm and kit rows (the Medic button's look as 58, or 57 with a robot kit alone; the Rescue button's as 148).
- `FUN_140507530`: the receiver's `+0x10` hand to none, the second list deleted, a current goal force-cleared; not the order queue.
- **Orders with nothing to do. Verified** in 1.0.65 with the Kenshi harness (a medic with every kit walking away from a squad mate, then the order; 5 runs each): 25, 249 and 60 on a
  healthy patient, 25 on one with all its damage bandaged, and the Medic (58) and Rescue (148) buttons with nobody to help leave the queue at once with the move before them, and the
  medic brakes to a stand within 6 to 13 units. 31 on somebody knocked out stops it the same way and stays queued. 25 on a part at 99 of 100 is carried out. A patient healed while the medic is on the way: the order leaves the queue and the medic
  still walks up. Meitou: `PlayerOrders.TryFront` and `EndReplaced`.

| Site | Trigger and conditions | Receiver | Order | Clear | Perm |
|---|---|---|---|---|---|
| Move order `FUN_1405d22b0` (Character slot 99) | interface; default task set first; Shift with a mover that takes a waypoint queues nothing; a running 29 is retargeted in place when its gate route (`FUN_1402eb070`) holds | the ordered character | 29 on the target or point | not Shift | 0 |
| `FUN_1405c9130` (slot 98) → `FUN_140508990` | Shift-queued moves of a player-faction character (`FUN_1407f5f50`, `FUN_1407fa850`) | the same | 29 at the back, only when the queue is not empty (else only a replan) | 0 | 0 |
| Posture setter `FUN_1405c7e20` | posture to 0 from another, not crippled, no 65 queued; a direct push (no check, no immediate update, no default reset) | itself | 65 | 1 | 0 |
| Character tick `FUN_1405d00b0` | every tick while ragdolled WHOLE and able to get up (`FUN_140598c20`), with no queued test ([staying low](ragdolls.md#staying-low)) | itself | 65 (an animal, or posture 0), 52 (posture 1, 2), none (3) | 1 | 0 |
| Take hit `FUN_1404391f0` → `FUN_140507cd0` | a landed blow, the fight off, not getting up, unless a shackled defender's 25% knock-out took it ([stagger](combat.md#fight-lifecycle-and-orders)) | itself | 147 at the front | 0 | 0 |
| `Task_Kidnapping` start `FUN_14034ffa0` | the roll failed and the victim is in a bed (`+0x2f8` 1) ([kidnapping](carry-loot.md#kidnapping)) | the victim | 116 | 1 | 0 |
| `Task_EatPrisoner` update `FUN_140353c50` | the target is not a robot, not in a cage (`+0x2f8` ≠ 2) and getting up (`+0x278`), after one bite | the eater | 35 Running away, target the prisoner | 1 | 0 |
| `Task_ReleasePrisoner` start `FUN_1403570a0` | the releaser's faction has `+0x40`, or it is of the player's faction ([release](economy.md#115-bail-and-sentence)) | the prisoner | 133 | 1 | 0 |
| Slave purchase `FUN_1406add20` (DA 42's window) | each ticked bought character ([buying](economy.md#12-slaves-prisoners-animals)) | it | 133 | 1 | 0 |
| Bail `FUN_1406ae170` (DA 43's window) | each bailed prisoner: 128 only when its event-51 call returned 0, then always 133, which wipes the 128 | the prisoner | 128, 133 | 1 | 0 |
| Building bought `FUN_1407ad6c0` (slot 81, action 2) | each member of the owner faction's platoons housed there, after the platoon's new home is picked ([ui-screens](ui-screens.md)) | it | 19 on the new home; with none 22, and the platoon's `+0x115` = 0 (`FUN_1407ebdd0`) | 1 | 0 |
| Prospect button `FUN_140721800` | the Prospecting window closed; the check passes | the character `FUN_1407f4ba0` gives | 150 | 1 | 0 |
| Slave state to 1 `FUN_14032e0d0`, `setChainedMode` `FUN_14032e590`, processing end `FUN_14035aa20` | after `FUN_140507530` and `FUN_140507280` (the job list destroyed); the order queue is kept ([Obedient Slave](#slave-work-shout-and-capture)) | the slave | job 187 toward the owner `+0x328` | - | 1 |
| CharacterHuman setup `FUN_14062ef70` (slot 111) | race `is robot` (`+0x7c`), not of the player's faction | itself | job 57 through `FUN_1405c8da0` (kept queue) | 0 | 1 |
| Loaders `FUN_140508e10`, `FUN_1405092d0` | save load ([save](../formats/save.md#order-queue)) | itself | the saved jobs; the saved queue into the second list | - | 1 / 0 |
| Dialogue effects `FUN_140680560` | 16 calls, all permanent 0 and building 0 but DA 33's; details in [dialogue effects](dialogue.md#effects) | see there | DA 52: 67; 40, 30, 10: 213 then 112; 29: 240 then 112, else 4; 33: 67; 56: 29; 2: 102; 16: 164; 17: 165; 34: 280; 7: 19; 55: 248; 6, 57: 101 | 1, but 0 for each 112 and DA 56's 29 | 0 |

Interface givers: `FUN_1407f9e20` gives every selected player-faction character that is not getting up (`+0x278`) the order, with Shift as the permanent flag and clear
unless its sixth argument is set, and sets its `+0xec` ([staying low](ragdolls.md#staying-low)); `FUN_1407fae70` the nearest such character, clear (Meitou: `OrderGiver.SkipGettingUp` takes the player's characters getting up out of every interface order, dropping one left with nobody); `FUN_1407fb410` the
quick right click on a character (26 Looting, 12 Talking on a standing NPC that talks); `FUN_1407f5a90` the Shift job giver ([perma-jobs](#perma-jobs)). **Verified**
(disassembly): the held menu's verbs (`FUN_1407a7f10` → `FUN_1407fa650`) pass 0, so a verb whose row has no job kind clears the queue with or without Shift (12 Talk
To among them: its registration in `FUN_140319a60` sets no `+4`). The building quick click `FUN_1407fc6e0` passes 0 to `FUN_1407fa650` for its slot-131 order, Build, Repair
and the Alt 207 (call sites `1407fc7c1`, `1407fc9ea`, `1407fcdb0`, `1407fd066`), so those clear too; only a door's own order (vfunc `0x418`, 72 or 73; call site `1407fc8f5`) goes
straight to `FUN_1407f9e20` with 1 and is appended, as is 235 Shoot At (`FUN_1407fb410`). `FUN_1405c95b0` (would push 1
Moving) is dead code: its only reference is a thunk nothing calls.

A carried character's order is its carrier's. **Verified** (decompile of both givers): `FUN_1407f9e20` and `FUN_1407fae70` swap each selected
character whose carried byte `+0x3d4` is set for the character its carrier handle `+0x380` names (`FUN_140798090`) when that one passes the giver's
faction test (`+0x250`), before the getting-up test and the order; `FUN_1407fae70` then measures from the carrier. The quick right click's lead
(`FUN_1407f4ba0`, the selected character nearest the target) takes no such swap. So with only a carried body selected a ground click walks its
carrier there with it (**Observed** in the original 1.0.68: one squad member carrying another, the carried one selected alone). With the carrier
selected as well the original gives the carrier the order twice; Meitou once (engine choice). Meitou: `PlayerRoster.Ordered` swaps for every giver's
order (`OrderGiver.ToCarriers`, a carrier the order's seat may order), and the interface's picks read the same swap on the snapshot
(`PlayerInterface.OrderTakers`): the nearest character a one-character order goes to, formation places, the medic, shackle and lockpick rows, and a
bed or cage click while a selected character's carrier carries it lays the body in (Put in Bed, Put in Cage; [ui-input](ui-input.md) "Building hover
and click").

### What clears the queue

**Verified**. The order queue and the second list are emptied (the job list is kept in every case) by:
- the ragdoll setter `FUN_1405d0db0` turning WHOLE (1) or CARRY (0x800) on, which knock-out, bleed-out and death request ([triggers](ragdolls.md#triggers)): it drops a carried
  body, deletes the running task (CharBody slot 12), runs `FUN_1405074a0`, empties the plan queue (`+0x300`, where the pick installs a plan, `FUN_14050d1b0`) and removes the
  character's Blackboard entries (`FUN_140269f30`); being picked up (`FUN_1405ce9c0` with 1) does the same wipe itself;
- every order given with clear, the get-up orders 65 / 52 above included;
- the talk tasks' ends: row 12's update and Task_TalktoPlayer's ([dialogue](dialogue.md#player-conversation));
- the stop key (`stop_movement`, event 0x16, `FUN_1407f6470`), which gives no order: for each selected character it stops the mover (slot 19), runs `FUN_1405074a0` (the goal
  dropped too) and ends the running body task (CharBody slot 12).

Not cleared by: the stop `FUN_1405c8330` (leg collapse, DA 6 / 7 / 34 / 55 / 57: it sets the task-ended flag `+0x26c`, calls the AI's vfunc `0x60`, empties the plan queue
`+0x300` and runs `FUN_140507530`, unless the current task's row has `+0x22`), enslaving (table above), the dialogue tail's `change AI` and `AI contract` (`FUN_140272430`,
`FUN_140272740`: they destroy only the members' job lists), or the body attach `FUN_1405ced90` (carry flag `+0x3d4` set, `+0x2f8` cleared, the running task marked done).
A queued order also leaves when it is popped ([source 1](#precedence)) or when its task ends: the plan end (`FUN_14050d7d0`) and the failed flag's handler (`FUN_14050d080`:
the target unreachable, the next task cannot start) pop the front when it matches the running task.
Meitou: the same for every character (`PlayerOrders.Wipe` at going down, being picked up and the Stop, the body's orders' clear flag; the leg collapse, enslaving and bed or
cage entry keep the queue; [simulation](../simulation.md#order-queue)).

### Immediate update

**Verified** (`FUN_140791b40`, its thunk `FUN_14001a5b9`; consumer `FUN_140787940` → `FUN_1407875c0`): one global deque of character handles (`DAT_1421348a0 + 0x170`). With
true the receiver's owner is pushed to the front (while fewer than 201 are queued), with false to the back (fewer than 151); one already queued is not added. Each frame the
consumer pops at most two from the front, removes each from that frame's logic batch (`+0x1d8`) and runs its logic tick (Character slot 80 `FUN_1405d00b0`, which runs the AI
update) at once. Callers passing "is of the player's faction" (so the player's go first): the order giver's clear path, `FUN_1405c8da0`, `Task_Stumble`'s end `FUN_140335040`;
passing false: the failed flag's handler `FUN_14050d080`, `underMeleeAttack` `FUN_140999f00`, `FUN_140999d50`, the take hit `FUN_1404391f0`, the TEMP ENEMY tagger
`FUN_1405cb0a0`.

### Held characters

**Verified**. The Blackboard request add has two callers, both first aid's ([requests](ai.md#requests)); the chooser has no conversation test (`FUN_140510ef0`, `FUN_140510d60`,
`FUN_14050e5b0`), and Character `+0x2f8` is written only by bed, cage, floor-sleep and carry code.
- **Carried, knocked out, dead**: no chooser (above); while ragdolled or carried (`FUN_1407d1440`) or in a bed or cage (`+0x2f8` ≠ 0) the mover is not updated (`FUN_1405d00b0`).
- **In a bed or cage**: the AI and the chooser run.
- **Conversation**: the dialogue window pauses the world, so nobody's AI runs; nothing else holds either party ([player conversation](dialogue.md#player-conversation)).
- **Trade, looting**: nobody is held ([who trades](economy.md#who-trades)); `Task_Loot_Order` (26) and `Task_Loot_AI` (3) stop only the looter.
- **Being treated**: request 62 Standing still at tier 3 ([medic jobs](#medic-jobs)).

## Combat goals

**Turret goals' finder and desire** (149, 222; finder `FUN_1408ccc70`, **Verified** structure; desire AI slot 35 `FUN_140598080`). The finder keeps the given turret when its component accepts the character in the same place (1.0), else takes the nearest unused turret around the character (`BuildingFinderTurrets_Unused`): factor 1.0 within 1500, else 0.3; in melee combat mode 0.8 within 600, else 0.05; none found, 0. Row 234 (man a turret) has its own finder, `FUN_1408ccfa0` (**Verified**: the registration's finder stub at `0x140007fa9` jumps to it in the exe bytes; body by decompile and disassembly): the given hand resolves only as a building (`FUN_140792910`); a turret given is kept as the target, anything else (a character, as under 32) clears it. The building filter is the squad's home building (the Ownerships `+0x38` hand, `FUN_1407956a0`), replaced by a given building's own indoor building (vfunc `0x1d8`). Candidates (`FUN_1409fc450`: the zone cells within one of the character's, test `FUN_1408daf70`): buildings whose use task is 146, usable (`canIUseThisBuilding` `FUN_140621230`, or the building's town is of the character's faction), whose town (`FUN_1400f6c20`) is the character's status town (Character slot 15 `FUN_1405c89b0`: status `+0x88`), whose indoor building equals the filter when one is set (Building slot 59 `FUN_140547530`: `isInsideBuilding` `+0x80`, else for a turret its `mounted` hand, slot 135 `FUN_140440560` `+0x478`), that accept the character (`FUN_1400f7c90`: already a user, or fewer users than max operators), that no squad mate's blackboard entry targets (`FUN_1402690e0`) and whose path is not impossible (`FUN_1405b0290`). The pick (`FUN_1408db140`): outside the player's faction the nearest (`FUN_1409faf80`); for the player's faction the best (f g)^2 over the sensed entries tagged ENEMY and not 0x18 (`FUN_140853960`), f the gun's slot 6 weight (`FUN_1404348e0`: 1.0 for an enemy before the gun, the building's facing `+0x458` against the way to it, `FUN_1409b1960`, the subtraction's order **Observed**; behind it 0.1 (`DAT_14167fad0`) for one outdoors (location type 0xb) or with vfunc `0x1e0`, and for one indoors 0.1 when the turret's slot 59 building is the enemy's and both are on one floor (vfunc `0x60`), else 0), g = 1 - d / (gun range (GunClass `+8`) x 1.1, or 40 with the `+0x450` object's `+0x12b`, Hold), 0 within 25 (`FUN_140435cf0`); none above 1e-6, a random candidate (`rand`, `FUN_1409b3b40`). The accept test reads no broken flag, and `Task_UseTurret` at a broken turret only asks a replan (`taskImpossible` `FUN_14050c890` sets the request byte), so the finder may take the broken turret again. Found: 1.0; none, 0.25 with a turret given, else 0. The desire (**Verified**, decompile) is 0 when carrying (`+0x348`) or Passive (`+0x450` object `+0x12c`) outside melee combat mode (`FUN_140436610`); for a player-faction character 1.0 at once with a 146 order queued (the deque, `FUN_140507c10`), else 0 with neither a 234 job (`FUN_140507200`) nor stat flag `+0x129` (Ranged), and its target's squared distance cut is 1e8 with the job, 62500 on Ranged alone; an NPC's cut is clamp(AI `+0x28`, the nearest enemy's squared distance, x 1.2, 10000, 1e6); 0 beyond the cut, which applies only to a building target (149 and 222 have `targeting` 0, 234 under 32 the character; a 146 node's is its turret); then 2.0 when enemies are sensed (AI `+0xbc`) and it mans a turret (Character `+0x260`, the turret handle that `TurretBuilding` slot 150 `FUN_140434d20` writes from `Task_UseTurret`'s update `FUN_1403474f0`), 0.4 when hungry (medical `+0x60` hunger level below 2.1, `+0x64` stomach buffer empty) sensing none, else 1.0. Meitou: `TownPlaceClaims.ClaimTurrets` takes, per member in order, the nearest turret no earlier member claimed to the character itself (the claims stand for "unused"; the claims are rebuilt each package cadence, so a taken turret is re-picked), `AiSystem.TurretFactor` for the factor and `AiSystem.TurretDesire` for slot 35 as decoded (manning: `CharacterCold.Gunning`).

**Melee row gates** (**Verified**: rows 4 and 227 of the TaskData table above; state 139 `FUN_140598e90` is the character's water state 3, 140 `FUN_140598ec0` the target's; 78 is the target's `+0x2f8 == 2`). A person's row 4 needs neither itself nor its target deep in the water; an animal's row 227 has no swim test but refuses an imprisoned target and needs it within 500 (state 41). A person's providers of state 7 are 4 and the shooting row 262 (5 and 61 are not providers, `+0x40`; 262 needs `!me swim` and is never planned, [combat](combat.md#arms)), so the plans through 13 (Self preservation, the protect goals), 21, 34 and Assault (goal 101 / 248) have no fight step on a target in deep water, nor for a fighter in it; the player's orders 5 and 61 test only the target. The plan step re-tests a running task's list B against the task's own target hand (`FUN_14050d970` -> `FUN_14060f940`, **Verified** decompile; rows 4, 5 and 61 leave `+0x16` clear), so a fight ends once that target, or for row 4 the fighter, is in deep water. Meitou: `CombatSystem.SwimBarred` (a person's fight: target, or the fighter outside an order's fight; an animal never), tested by `AiSystem.AttackRowBlocked` and the pickers of 13 and the protect goals (factor 0), by `CombatSystem.CanEngage` for every fight start and the check of the orders whose finder picks (16, 101, 248), and by the fight orders' `CanRun` and `StillHolds` (the order waits queued), and each tick on the fight's task target (`CombatSystem.SwimStopped`: the fight ends, an order's through the decision step; #778). **Verified** (decompile): the fight's own target choice (`FUN_140666ee0`, stored at CombatClassAI `+0x290` by `FUN_140665580`) writes no task hand, and `Task_MeleeAttack`'s update (`FUN_14034ca40`) neither, while the swim evaluators have no caller but their registration; so a fighter out of deep water may switch to a swimmer and keep fighting it (Meitou's `ChooseTarget` likewise). A person in deep water under threat has no fight chain (4 and 262 need `!me swim`, which no row provides; 5 is flagged `+0x40` and `FUN_14060fe30` skips it), so 32 plans 35 Running away (`SelfPreservation.Runs`).

**Verified** (registrations in `FUN_140319a60`, finder/desire stubs resolved by disassembly); readings of the finders' tests **Observed**.

- 45 Bodyguard (the NPC goal; `Task_Blank`): desire AI slot 44 `FUN_1405991c0` (**Verified**): 1 when its target hand is the character itself or the character senses the target now (its entry seen or heard, `+0x38` / `+0x39`), else 0; no finder, list B `!16 !39`, neither acts nor an effect, crowd 0.9. So while list B holds the scorer drops it (it can run and makes no task); while the target (16) or the character itself (39) has a threat within 40 the plan runs a provider first: 13 Attacking attackers of for 16, and 13, 35 Running away or 234 Turret guard for 39 (their list A; 234 never completes there, its 146 needing !158, the same `+0x2b0` that 39 is unmet on), and the chooser's end gives the task system the goal's target, which the fight's target choice reads ([combat](combat.md#attack-slots-and-circling)) (**Observed**, from the planner rules and the row lists; which provider and whose attacker a plan for 39 alone takes is not decoded, so the [precedence](#precedence) reading that a bodyguard fights its own attacker stays a reading). In the base data it is `Bodyguard for leader` (target Leader) or `Bodyguard mission target` (SquadMission), urgent, in 32 packages (**Verified**, base-data census). Meitou (`AiSystem.BodyguardDesire`, `BodyguardPick`): the desire as decoded (sensed now: the last look's senses); its pick is factor 0 while neither its target hand's character nor itself has an immediate threat, else that character's best attacker (row 13's pick, the character counted), fought as the goal's fight. The hand is the goal's own (**Verified**: `FUN_1402704e0` fills it by `targeting`, LEADER the squad leader `FUN_14079aea0`, SQUAD_MISSION the contract's mission target `FUN_140269b60`; `FUN_14060fd80` passes it to the desire), other targetings leave it empty. Meitou resolves it in `AiSystem.Guarded` for the desire, the pick and the scorer's state 16 (`AiSystem.PlanContext.FollowedThreatened`); an empty hand (a SquadMission one without a mission target) gives desire 0.
- 16 ATTACK_ENEMIES: effect state 6 `isNoEnemiesInVicinity` (registered without an evaluator). Finder `FUN_14059f3a0` walks the
  looker's sensed characters tagged SENSE_ENEMY and not KO, ally or 0x300 (mask 4, 0x308; [sense tags](perception.md#sense-tags-who-is-an-enemy); the KO bit is set for a carried character too, so one that came round on a shoulder is nobody's target: Meitou `AggroSystem.Targetable`; **Observed**, original 1.0.65, #1024 save: a thrall carried the awake intruder to the exit and nobody attacked it)
  that are seen or heard (entry +0x38 / +0x39), drops those whose faction the looker's own table coexists with (`FUN_1406b23c0`, **Verified**: one way, the looker's list only; Meitou `AggroSystem.AttacksOnSight`) and keeps those passing `FUN_140598630` and `FUN_140599f30` (the post
  and area tests, [perception](perception.md#the-attack-on-sight-tests)); `FUN_14059e300` picks the target. Before those tests an entry is skipped when its posture is not 0
  (vfunc 0x368; staying low, crawling) and it stands in a building (**Verified**, finder body; Meitou `MedicalState.Prone` and `SightMap.BuildingOf`), the posture test being replaced for a chained slave
  of the looker's faction (`FUN_14032e2a0`: chain flag `+0x320`, owner faction the looker's) by its slave state (`FUN_1405c8aa0`): skipped while 1, a target once 2 (escaped); also needed: global `DAT_142133f54` set or the
  target's campaign (`FUN_1409c4b90`, **Verified** by disassembly: its faction's war manager forces record for its platoon, none without a platoon) null or in a phase other than 0 (`+0xc0`): a campaign
  still marching to its target is not attacked on sight. `DAT_142133f54` (initial 0) has this one reader and no writer in the decompile (**Observed**). Meitou `AggroSystem.FinderDrops`,
  `CharacterFacts.MarchingToCampaign`. Also needed (first of all): the target's platoon (`FUN_140791b10`: Character `+0x658`, else its faction's default platoon `FUN_1406b9c60`; `+0x78`) is no
  `UniquePlatoon`: `Platoon` vfunc `0xb0` is `FUN_1407f22f0` (0) and only `UniquePlatoon`'s `FUN_1409b0680` returns the platoon (**Verified**, vtables); a `UniquePlatoon` is made from an
  UNIQUE_SQUAD_TEMPLATE or a saved PLATOON with `special` (`FUN_14057c6f0`), and no base record names either UNIQUE_SQUAD_TEMPLATE (**Verified**, probe), so only mods reach it
  (Meitou `CharacterFacts.UniquePlatoon`; a character with no squad counts as in none). The pick goes through the target score, so the [leave-alone test](combat.md#attack-slots-and-circling) applies too. Factor 1 with a target, else 0. This is the attack on sight.
- 144 TERRITORIAL_AGGRESSION_BUT_DONT_LEAVE_HOME ("Home territory aggression", finder `FUN_14059fd70`, **Verified** stub): SENSE_ENEMY
  entries (mask 4, 0x208) within 1.3 x the home town's radius (`FUN_140926d50`, factor `DAT_14169bb40` = 1.3, read-only; ground-plane squared distance, strict; a
  NEST_MARKER home contains nobody), or outside it in the looker's own building (**Observed**: the enemy's and the looker's building hands match, the looker's not null; the
  looker indoors), skipping a slave whose owner's faction is an ally (a slave of a neutral or enemy owner is a target); with no home town it is
  `FUN_14059fa70` (the same mask, no circle, but only an entry seen or heard now, and with the area test `FUN_140599f30`). With a home town the finder does not ask
  whether the enemy is seen or heard now (**Verified**; Meitou `AggroSystem.Pick`), so a guard goes on after one it lost sight of until the entry decays. The running goal is scored with this finder as well, so a chase out of the circle ends
  ([leaving a fight](combat.md#leaving-a-fight)). Meitou: the squad's town (`Blackboard.Town`), else its nest (a NEST town, 1250 x mult, round the nest centre; a save's wild squads have none), and `TownData.Radius`. 21 ATTACK_ENEMIES_AND_NEUTRALS
  (`FUN_14059f720`) takes mask 6 (neutral or enemy, 0x308) and drops a faction the looker's coexists with (one way, neutrals too); `FUN_1408569a0`
  (leave alone, also in `FUN_14059fa70`) then drops, for a looker whose faction has no player flag (`+0x250`), whose squad holds no TEMP_ENEMY on the target
  (`FUN_140678960` tag 4) and whose faction is not hostile to the target's (relation above -30, `FUN_1406b25d0`), a target with diplomatic status (`FUN_140796240` flag 0: NPC class 5,
  biome not factored in) or whose campaign is in phase 0 (`FUN_1409c4b90`); **Verified** by decompile and disassembly. The same test gates the target score `FUN_14059e300`,
  which every finder here picks by (16, 21, 144 with or without its circle, 34, 41, 101), with its player-faction branch ([target score](combat.md#attack-slots-and-circling)).
  Meitou `LeaveAlone.Spares`, in the score (`AggroSystem.Score`, `AiSystem.AssaultTargetFor`, `CombatSystem.Consider`).
- 143 PROTECT_OWN_SQUAD ("Protect close allies"): effect `!isAggressionTowards` (state 16, evaluator `FUN_14059de10`: the target
  resolves to a character whose AI-side object is set and byte +0x2b0 is set). Finder `FUN_14099d510` scores
  each squad mate (the platoon's active members, the looker included) that passes `FUN_140855960(sense, mate, 1)` (**Verified**: the looker itself; else a mate in its own sensed map that is seen or
  heard now; a mate missing from the map falls to a hand comparison; a far mate never counts) by its fight threat `FUN_14099a190` (below), the best capped at 1.2
  (`DAT_1416852f0`); with none above 0 it falls back to the looker character's Ownerships list (`FUN_1407956a0(+0x2f8)`, types 1 and 0x5b) at 0.1 x the threat, sensed now, no state filter (**Verified**; Meitou `AiSystem.OwnedFallback`: the slaves of the squad, `SlaveMaster`). The desire is not 1: the registration's stub `LAB_140021436` jumps to
  `FUN_1403184a0`, AI vtable `+0x70` (slot 14 `FUN_140599b90`, 15's desire, **Verified** by disassembly), so the score is 15's sensed-ally value x this
  finder's: a weak pull for one attacker, a strong one for a gang. Achieved by 13 "Attacking attackers of" (list A `!16, !39, !12*`).
- The fight threat `FUN_14099a190` (**Verified**, disassembly; constants read from the exe), on the character's `CombatClassAI`: 0 when it is down (vfunc 0x30); 0.01 when exactly one attacker is
  on its engaged list (askers, at most 5) and that attacker's own list plus its refused-askers counter is above 1 (someone else fights it); else 0.25 n - 0.2 for n listed attackers (0 for none:
  1 gives 0.05, 2 0.30, 5 1.05), raised to 0.1 x its senses' threat sum towards it (AI +0xb0); then 0.01 when it is in a fight task and the value is 0 or less. So an ally counts while it is
  attacked, threatened or fighting, not merely while it "holds a target". Readers: 143's and 15's finders, row state 12 `isAlliesFighting` and `FUN_14099a3e0` (a platoon member above 0).
  Meitou (`CombatSystem.FightThreat`): n is its engaged list: the standing fighters whose target it is that joined it (`Listed`), shoot at it (a shooter stands on the list while it targets) or were pushed by an alert (`OnEngagedList`), and the alerts' entries that do not fight it (`AlertedNotFighting`: a turret's gunner, a failed knock-out's attacker). A fighter still walking a path to it (states 10/11 ask no place) is not counted: **Observed** (#1744's save, the Black Dog HQ under Universal Wasteland Expansion, headless probe): counting such a chaser 625 away made a 143-only squad leader protect the mate it chased, whose attacker row 13 could not reach, and the leader stood guard while her squad fought beside her; "someone else fights it" is that attacker's own count above 1, and the threat sum
  adds 1 per threat (the original adds the threats' aggression).
- 15 / 288 PROTECT_ALLIES ("Protect allies", "protect allies - dont leave town"; finder `FUN_14099ca10` at +0x160 for both, **Verified** registration):
  the same shape as 143 over the sensed entries tagged SENSE_ALLY (mask 1, 0x208, so neither KO nor imprisoned ones; Meitou excludes both: `SenseTag.Ko | Imprisoned`; same faction or relation >= 50) that are seen or heard, scored by the fight threat
  `FUN_14099a190` (no distance factor for an NPC looker; a player-faction one: [Precedence](#precedence)), capped at 1.2. A second loop runs only when the first found no ally above 0 (`plVar19` null): the entries of the Ownerships hand list `FUN_1407956a0(character)+0x10` (type 1 character or 0x5b squad) that the looker senses now, not down, slave state below 2, scored by the fight threat x 0.1 (`DAT_14167fad0`) and skipped when `FUN_140998790` holds (the candidate's own target, hand `+0x2a0`, is of the looker's faction or an ally, relation 50 `DAT_141683170`). The list is the platoon's ownerships (**Observed**: the medic finder's slave pass `FUN_14099f690` reads the same list as the squad's slaves; for the player it is the player's whole ownerships), so for an NPC squad its owned slaves; Meitou `AiSystem.OwnedScan` (slaves with `SlaveMaster` = the squad). 288 is registered exactly as 15 (**Verified**: the two registration blocks
  differ only in the task id; the same finder, desire and flags; no code compares 288): "dont leave town" is only the mod record's name. The same-town variant `FUN_14099cf80` is never registered
  (**Verified**, no reference in the exe). Desire `FUN_140599b90` (**Verified**): 0 while sneaking and not in combat mode, while Passive (in a fight too) and for an enslaved character holding job
  187; else the finder's **first** sensed ally above 0 (called with its stop-at-first flag: returned at once, not capped at 1.2; **Verified**, `FUN_140599b90` passes 1 to `FUN_14099ca10`), x0.5 while carrying. The chooser multiplies it by the finder's best (capped) value (`AiSystem.ProtectScan`). The same rule scores a player character's goal 15 (its finder adds the distance falloff and the squaring for another faction's ally): desire x factor, so a lone ally's value is squared. Meitou: one finder for every looker, `AiSystem.ScanAllies` (`ProtectScan`; `PlayerFactionWeigh` for a player-faction looker). Base data (**Verified**, `gamedata_base.txt`): 15 is in the role lists of 87 AI packages (65 Leader, 56 Squad, 6 Squad2, no Slave list) and in the `AI Goals` of the FACTION Nameless (the player's) and of five CHARACTER records (Bodyguard, Bodyguard adv, High Paladin, Outpost guard, Protector Of The Flame), which setupAI does not read (it loads the faction's and the race's, `FUN_140621b70`); no other faction or race lists it, so an NPC weighs 15 only through its package. A slave or escaped slave (status int 1 or 2) is defended only when the looker passes `FUN_140997e80`
  (**Verified**, latched once a pass): its faction is a bandit one (fundamental type 8), or it is in no town, or that town's owner books no bounties (Meitou:
  `AiSystem.SlaveHelpAllowed`). An ally of another faction counts for an NPC looker; only a player-faction looker
  needs the global +0x111 and squares the weight ([Help Allies](#squad-ai-options)). Achieved by 13 "Attacking attackers of"
  (`FUN_14099c3b0`): the protected one's attackers that it or the looker senses and that reach it are taken (**Verified**, decompile: a candidate shooting at a target not down, `FUN_1404366b0`: its ranged controller `+0x2f0` active, flag `+0x36`, which `FUN_140434570` sets for a turret's gunner and the shooting task, reaches while the protected one is within its gun's range, `FUN_140436860`: squared distance under h × range²; any other within 150 of it, 3D squared distance under 22500 `DAT_1416e345c`), when either regards
  the other an enemy (slot 125, the candidate's with the disguise flag) or the attacker's AI +0x2a4 equals the goal target's id (read as "it is attacking the protected one"),
  and never one the looker regards an ally (slot 126; the test **Verified**, decompile; the +0x2a4 reading **Observed**). On that reading relations do not matter (a neutral attacking an ally is fought), which agrees with
  the owner's report that the original's guards fight skimmers. Candidates (`FUN_1405cb150`, **Verified**): the subject's engaged list, then its threats list, then its own target while
  in combat mode, all appended; when that is empty the finder copies the same threats list again. All passing ones go to `chooseBestAttackTarget` (`FUN_14059e300`, the target score): the best is taken
  (**Verified**). So a squad joins its leader's fight with a neutral that never hits back (**Verified** with the harness on the original 1.0.65,
  #2890's save, twice): a wolf pack asleep at its nest (175) whose leader took goal 21 on a passing player character (relation 0) that only ran
  took 15 on all five members on one frame, those still asleep too, once the player character was within about 150 of the leader (the reach
  above); the leader's own target passes the filter because the player character's squad holds TEMP ENEMY on the pack, a tag
  that covers a whole squad ([squad memory](dialogue.md#squad-memory)). Meitou: `CombatSystem.BestAttackerOf` picks each joiner's attacker (the reach `ReachesSubject`, its 150 on the ground plane; the sense tests left out; the engaged list is the fighters whose target the subject is, then `AlertedAttackers`); a player character's own 15 is in [Precedence](#precedence).
  Once in the fight, the joiner re-targets by the fight's own lists and then any sensed enemy (the aggro mode that would stop that is 0 for every character, **Verified**: no code writes it), so
  no leash holds it near the one it protected. Gate guards (`Gate guard -no turrets`
  and those inheriting it) list 15, `Gate guard stay in town -no turrets` 288 (**Verified**, package dump).
- 34 ATTACK_TROUBLE_MAKERS ("Law enforcer"; row 34 "Attacking trouble makers", flags 0x21, list A `!29`, effect 7; **Verified** registration in `FUN_140319a60`: desire thunk
  `0x1400215ee` = AI slot 19, 1; finder at +0x160 thunk `0x140052fe0` → `FUN_14099baa0`). Finder (**Verified** structure, field meanings **Observed**): factor 0 while the looker's
  current town (`getCurrentTownLocation`, vfunc 0x78) is null. Else two passes over sensed entries, neither testing seen or heard (**Verified** iterator masks: pass 1 SENSE_ENEMY, pass 2
  SENSE_NEUTRAL, both excluding SENSE_KO), each candidate in the looker's current town and passing the area test `FUN_140599f30`: (1) one whose status object (Character `+0x1a0`, vfunc 0x70) has `+0xac` above 0 or that the looker's squad memory
  tags AGGRESSOR (short tag 2, `FUN_140678960` → `FUN_140678830`); (2) one whose NPC class (status `+0xdc`) is not 1 law enforcement, 3 trader or 5 diplomat (class 2 military
  only when its squad's home town (`FUN_1407956a0` +0x30, **Observed**) is not the looker's town and its faction is not in that town's resident factions (`+0xf0`)), passing `FUN_14099b820`: not class 7; `+0xac` above 0, AGGRESSOR, or `+0xa0` above 0 with class 8 or an animal; and attacking
  (`FUN_1405ca6f0` → `FUN_1405c92d0`, **Verified**: the attacker's own posture below 3 (not playing dead, not out), its status `+0x68` target hand V, and the attacker in combat mode, or holding position (`CharStats +0x12b`) with V within 40 (`DAT_141685344`); V's own combat mode is not read) a victim V that the looker regards as an ally (vfunc 0x3f0) or an
  innocent (no bounty with the looker's faction, not class 7 or 8, V `+0x148` below 1, and the attacker's faction is a bandit one (`+0x34` 8) or `not real` (`+0x1d0`), or V does not regard
  the looker an enemy, is no animal and not class 6 or 8). V `+0x148` is `BountyManager::committingCrime` (crimes at Character `+0xf0`, field `+0x58`; KenshiLib 1ce4a16 layout,
  **Observed**): V has no crime in progress. So the police of a town defend a stranger, the player included, from bandits attacking it there.
  The best by `chooseBestAttackTarget` `FUN_14059e300`; factor 1. **Verified** (base data, the four official files): the
  `Shop` and `Shop-24hr` packages list 34 for the Squad and Squad2 roles (0-24 h, weight 1), next to 143, so every vanilla shop guard has it and the shopkeeper (Leader) has 143 only.
  Meitou (`AggroSystem.FindTroubleMaker`): both passes over the looker's sense entries (not KO, seen or heard or not) in its current town (`AiSystem.TownAt`); "intends aggression" is the TaskData
  intended aggression (+0x24, below) of the candidate's current goal (the started order's row for an order-owned task such as 240 arrest, the AI goal for a goal duty such as 204 or an AI-owned fight, else the fight's row with defence row 13 at 0, else the AI goal or running row; `TaskAggression.OfGoal`) and +0xa0 that of its running
  row; the class-2 resident-factions test stands on the town's owner faction; pass 2's victim is the attacker's fight target while the attacker fights
  (`AggroSystem.AttacksProtected`; the hold-position variant is not modelled), an ally by faction or `AggroSystem.Innocent` (the bounty of the looker's faction, `CharacterCold.Pending`
  for `+0x148`, "regards the looker an enemy" read as V's faction hostile to the looker's); the area test is not modelled.
- TaskData +0x24, the intended aggression (**Verified**, registrations in `FUN_140319a60`; the AI's state broadcast `FUN_14050ed60` copies the current goal's to status +0xac, `getIntendedAggression`,
  and the running task's to +0xa0): 1 for 4 / 227 Attacking, 262 / 263 / 266 Shooting, 228 Taking out, 61 Attacking target unprovoked, 101 Assault, 248 Attacking Squad, 16, 21, 144, 41 Fighting for
  master, 146 / 235 Turret gunner, 131 / 244 food grabbing; 0.5 for 13 Attacking attackers of; 0 for 34, 15, 143, 288, 32 and most rows; negative for the lockpicking, medic, repair, robotics and
  engineer rows, 7 Sheathing and 35 Running away (-0.5; the others are not transcribed). The AGGRESSOR tag (short-term tag 2) is written only by the dialogue effects DA 7 GO_HOME and DA 34
  RUN_AWAY on their target and lasts 7 h (**Verified**, `FUN_140680560`), so a plain fight never sets it.
- 101 DEFEAT_SQUAD ("Assault on target squad", `targeting` 3 = the squad's mission target; row `Assault`: list B `!47`, effect 7; desire AI slot 19 = 1 times the finder's
  factor; carried by the packages `Assault target squad` and `(agg)`, signal 8, and by dialogue `AI contract`s). Finder `FUN_140793eb0` (**Verified**): the goal's target
  hand must be a character (type 1 or 0x22);
  (b) pass the area test `FUN_140599f30` (**Observed**, [perception](perception.md#the-attack-on-sight-tests): in the home town, within ROAM_FAR's 6517 of the character, or fighting it);
  (c) are not imprisoned (`+0x2f8` != 2, [carry-loot](carry-loot.md)); (d) are standing, character vfunc `0x368` == 0 (not crawling, not ragdolled, so not knocked out or dead).
  The kept ones go to `chooseBestAttackTarget` `FUN_14059e300` (the [target score](combat.md), which also drops ragdolls and carried ones (`FUN_1407d1440`), allies by faction `FUN_1406b2630` unless slaves,
  the leave-alone cases and members it found no path to): the **best by score**, not the nearest, becomes the target hand. Factor `DAT_14167c308` = 1.0f
  (**Verified**, `data_values.txt`) with a pick, else 0. A pure 0/1 gate; the plan from there (a provider of `isTargetDown`, such as 4 Attacking) is the planner's.
  Meitou: `AiBehaviour.Assault`, `AiSystem.AssaultTargetFor`. Goal target = the contract's mission target (`StartContract`, from dialogue's `AI contract`); no mission target,
  or a goal not aimed at it, gives 0. Known = an entry of the looker's senses (`CharacterFacts.Knows`) or the mission target itself. The plan is the goal
  alone (engine choice: the walk and the weapon are the combat system's); the serial step sends a non-defensive `AttackOrder` to the picked member, the character alone
  (as dialogue's attack effects: its mates join through their own stance), and when the fight ends the next think picks the next standing member. Not modelled: the
  `+0x280` branch, entry age. 248 "Attacking Squad" has the same row shape and the same finder (`FUN_140793eb0`; its commitment is 0.3 + r x 2 h and it has no desire override): Meitou maps it to the assault behaviour of 101. No AI_TASK record of the merged base data has enum 248 (goal lists name AI_TASK records), so only a mod reaches it.
- 32 SELF_PRESERVATION and 35 RUN_AWAY (**Verified** unless marked: `FUN_140319a60` registrations, stub bytes read from the exe, `Character::setupAI` `FUN_140621b70`). `setupAI` gives **every**
  character goal 14 (weight 0.1) and goal 32 (weight 1, target itself, tier 3); the race `AI Goals` (30 races list 32) may add it again. Row 32: flags 0x65, list A `!159`, no B, effect `!39`;
  desire AI slot 17 (`FUN_140599d20`, [combat](combat.md#fight-lifecycle-and-orders): 1 with a threat within 40, 0.7 with an attacking threat within 181.7, else 0); its finder stub jumps to `FUN_1405985e0`,
  which copies the character's own hand and returns 1.0. The goal row does not act, so the planner goes down to the providers of `!39` (list A holds it), in ascending type: 13 (flags 0x61,
  needs a target, list A `!16, !39, !12`, effect 7, desire slot 19 = 1, finder `AI::findAttackerOf` `FUN_14099c3b0`; leads to 4 / 262 / 266), 35 (flags 0x61, A `!39, 6`, B `60, !26`,
  desire slot 55 `FUN_1405a34e0`: 1.0 for a crippled character, else 0.001; its player-faction branch below) and 234 Turret guard (flags 0x1 only, desire slot 35 `FUN_140598080`).
  - **Scoring** (**Verified**, `FUN_14050df10`, `FUN_14060f570`, `FUN_14050c8e0`, `FUN_14032dee0`; 32 has no case of its own in the factory `FUN_14032ebd0`, so its slot 4 is
    `Task_Blank`'s): 32 not current is dropped before any plan while the senses' threats count is 0, as its list A `!159` holds, its base finished test holds (+0x15 clear) and its effect
    test holds unasked (+0x120 set). The count is the look's: the AI update's sense pass (`FUN_1405112b0` → `FUN_14085a8d0` → `FUN_14085a070`) zeroes it and refills it with the sensed
    characters of another faction whose AI target is this one and who pass `FUN_1405c92d0` (`FUN_140854370`), before the chooser. An `attackTarget` push (`FUN_1405cb0a0`: appends to the
    list, forces the sense, aggression 4, queues an immediate update `FUN_14001a5b9`) only raises the immediate flag `+0x2b0` at the logic tick before (`FUN_1404378f0`), so a
    crime's victim, an alarm's investigator or a failed knock-out's target whose culprit is not fighting it has no 32 from that push, whatever its body. A crime's victim that witnesses the crime pushes the culprit from its own perception update inside the sense pass (`FUN_14085a070` → `FUN_1408593d0` → `FUN_1408580d0` → `FUN_140854d10`, **Verified**: the update runs only for an entry sensed (seen or heard) at that pass, and the push only when the crime's victim is the witness), after the clear, so the culprit is on the list when its chooser runs, on every pass that senses it while the crime is pending, and 32 fights it; a crippled one crawls away (table below). Meitou: `CrimeSystem.Witnesses` and `Sensed` record the culprit (`AggroSystem.Witness`, `SenseBlock.Witnessed`, until the next witness sweep), and each look that senses it puts it back on the list; slot 17's 0.7 band takes it only with an aggressive running task (status `+0xa0`, `FUN_140599d20`, **Verified**), within 40 the immediate flag (**Verified** with the harness on the original 1.0.65, 6 failed stealth knock-outs on the Sho-Battai Baker by a passive attacker standing idle: the miss's push held one frame and the Baker went back to Shopkeeper; 2 to 3 s later, once it saw the sneaker, the culprit was on its threats list again with no aggression of its own and the Baker took 32). (The pass is skipped once after a look
    flagged `+0x1d0` by `FUN_14085a770`, which has no caller in the decompile.) With a threat on the list 32 weighs slot 17's level; 0 is no candidate.
  - **Planning** (**Verified**, `FUN_14050f800`, `FUN_14051c240`, `FUN_14051bae0`, `FUN_14051b500`, `FUN_14051ad80`, `FUN_140519730`, `FUN_140519070`, `FUN_14050f4f0`,
    `FUN_14051b160`, `FUN_14051ac20`, `FUN_14051b980`): the root's finder is asked first (none: the plan fails); a node's g and h are its row's desire, a child's g the least of its own and
    its parent's; a provider is made only with a desire above 0, and a needs-target one only while its parent's finder took a target, else the state gets the dead end 104 (made unexpanded,
    desire slot 19, never accepted); the open list gives the highest g + h, the first on a tie; a node without a finder that acts and can run, or one repeating an ancestor or a queued
    task, is accepted, and `FUN_14050f4f0` walks its chain to the root, prunes the states its rows' lists A give (`FUN_14051ac20`) and goes on from an ancestor still wanting one.
    Under 32: 13 at 2, 35 at 1 + 1 crippled or 0.002, and 234 (human repertoire only). Row 4's desire (slot 53, `FUN_1405a4260`) is 0 with no working arm (medical `+0x165`, `+0x166`
    both false), 0.1 for a crippled character with a threat within 40 or of the player's faction (0 for a non-unique NPC with nothing close), else 1 (x0.1 Ranged, x0.5 squad not intact).
    | Character | Attacker on its threats list | Push only / nothing |
    |---|---|---|
    | can fight | `[4, 13, 32]`: it fights its attacker | no 32 |
    | crippled NPC | `[35, 32]` (35 at 2 is taken before 4 at 0.2): it **crawls away** (a crime's victim also once it witnesses the crime) | no 32: it stays put |
    | crippled, player faction, an arm working | 35 is 0: `[4, 13, 32]` at 0.1, it fights lying down | no 32 |
    | no working arm | 4 is not made, 13 dead-ends at 7: `[35, 32]` at 0.001, it runs (a player-faction one only when slot 55's vetoes leave 35 above 0; else no plan) | no 32 |
    13's finder taking no one (`findAttackerOf` answers 0) dead-ends the same way, so 32 runs on 35 at its desire. 35's `!26` holds although a crippled character lies down (state 26
    `FUN_140599e90` answers false for it) and the crippled repertoire (0x40, set with posture 1 or 2 by `FUN_1405c7e20`) has no stand-up row (28 and 65 are 0x25); a crippled NPC has no
    attack on sight either (goal 16's desire is 0 unless standing). 234's desire is slot 35's (the turret goals' paragraph above; its target here the character itself, so no distance cut): 1 for an NPC, 2 only while it already mans a turret with enemies sensed; a player-faction character's is 0 without a 146 queued, a 234 job or Ranged. At 1, 234 ties 13 and comes after it (13 is made first; `TaskPlanner` takes the first of equal g + h, as the original's open list). Its effect (using the target turret) is provided by 146 only, which needs !158 (**Verified**, registration `FUN_140319a60`: `0x9e` false), the `+0x2b0` byte that makes 32's desire 1 (`FUN_140599d20` returns 1.0 on it before any distance test), so at 1 the chain through 234 dead-ends and 13 or 35 plans as in the table. At 0.7 (an attacking threat within 181.7, nothing within 40; `FUN_140519730` takes the first of equal g + h, children appended) the open list after 13 is 35, 234, then 13's 4 and 262; 234 (1.7) is taken out before them and, with a turret found (finder `FUN_1408ccfa0`, list B 38 `hasOneWorkingArm`, no provider), appends 146 Turret gunner at min(its slot 35 desire, 0.7) + that desire, which comes after 4 and 262 on a tie: 146 wins when row 4 is worth under 1 (x0.1 Ranged, which every NPC has; x0.5 a squad not intact: platoon `FUN_1407ac7b0`) and 262 (slot 54) is not made or worth less, or when the chain through 13 dead-ends; ahead of 35 at 0.002. With no turret it dead-ends. A character already manning (slot 35 at 2) takes 234 and its 146 at 2.7 before 13.
  - 35's entries: 60 `LOCATION_IS_ACCESSIBLE` (`FUN_1405a2710`, 0 behind a locked gate in town walls, [combat](combat.md#fight-lifecycle-and-orders)) and `!26` (a character staying low must stand first).
  State evaluators: 39 `isAggressionTowardsMe` = Character `+0x2b0` (`iAmBeingMeleeAttacked immediate`, `FUN_14059de10`); 159 = the senses' threat count `+0x58` non-zero (`FUN_140436720`); 6 `isNoEnemiesInVicinity` =
  AI `+0xbc` == 0 (`FUN_140597630`; SensoryData `numEnemies`, **Verified**: [senses](perception.md#senses)).
  `Task_Runaway` (35, 280): start `FUN_14034b440` (first run: from the mean position of the sensed threats with positive aggression, by 2000 + 400 r, mover speed field `+0xbc` set to 999); update `FUN_140336820`
  (when the mover stops or is within 200 of its destination: a hop of 1000 + 400 r from where it stands, x and z uniform in [-1, 1] normalised). It has no end of its own: the planner drops it when its goal does
  (under 32, when the threat level falls to 0; as a goal of its own, when its list A `!39, 6` holds, **Observed**). 35 is also a goal of the package `Leader flees while guards fight` (Leader: `Go Home (Run away)`,
  `Run away!`) and of the Slave lists of four police-station packages, all day (**Verified**, base data: `police station patrol`, `Police Station`,
  `empire police station`, `empire vault prison`; 0.001 for an NPC). As a goal of its own it [commits](#desire-and-commitment) (0.05 + r x 0.1 h):
  priority 3, so until then only an order (a stagger's 147 among them), a replan request (a blow, the melee alert: it stops the task, and the update clears a goal
  left with none) or its list A (the update's plan step) ends it, and 32 at 0.7 or 1 does not take over ([committed mode](#precedence)); then it no longer holds:
  row 35 has no `+0x21`, so no replan is asked and it stays current with the scorer's cap 0.05, which any goal above that outscores (Meitou the same). Committed mode reads the current goal, so it does not hold a run under 32.
  Meitou: `SelfPreservation` (the two desires, the choice), `CombatSystem.ThreatLevel` (slot 17), goal 32 as `AiSystem.SelfPreservationGoal` (once per NPC mind, the list entries ignored), a priority-3
  goal of the chooser like the combat goals, no candidate while not current with no threat on the senses' list (`AiSystem.SelfPreservationDesire`, `CombatSystem.Threatened`). Its plan
  (`AiSystem.SelfPreservationPlans`, the table above, for NPC and player-faction minds; a player-faction mind's 35 desire is `AiSystem.PlayerSideRowRunDesire`) is `[35, 32]` when 35
  wins (`SelfPreservation.RunsAt`), else `[13, 32]` when row 4 is worth anything and row 13 finds an attacker of its own (`AiSystem.SelfDefencePick`: `CombatSystem.BestAttackerOf` with
  the character as subject and looker, its engaged list, threats and own target at any distance; a crawling one's too; a turret gunner takes no shooter, engine), else `[35, 32]` when 13's
  finder took no one and 35 can run, else none and the next goal is tried; `FleeSystem` runs the planned 35 while a threat stands (no second body test). The fight starts as a goal fight (`SendFights`, a defence, not in the aggro log) and is the AI's own: kept while 32 is chosen (a threat on its list beyond 181.7 keeps it at
  0.7, standing for list A `!159`, engine), left for a higher goal. 35 is acted out by
  `FleeSystem` (the squads' run: first run from the threats' centre, hops, `CharacterCold.Fleeing`): the AI asks (`AiMind.FleeRequest`), a fighter is stopped first. The run is the goal's task (row 35,
  a goal's provenance, `FleeSystem.GoalFlight`) and the runner's chooser runs on (`AiSystem.RunsOwnFlight` holds it): the flight ends when 32 or the goal 35 does (another winner's task replaces the run,
  or no goal of the run is current: `FleeSystem.FlightGoes`). A goal 35 commits (`TaskProfiles`; rolled in `AiSystem.TakeUp`, and in `InFight` when it becomes current
  in a fight): its committed stop (`TierRungs.Begin`) keeps the run while its hours last. A runner whose mind was dropped since stops when no threat attacks it within 181.7 (a player-faction one then stands, an NPC wanders); a broken squad's (the optional
  `FleeSystem.SquadBreak`, which the original has no equivalent of: [perception](perception.md#retreat-and-memory)) when no enemy is in sight and nobody attacks it.
  `Task_Runaway`'s start and update test no faction (**Verified**, `FUN_14034b440`, `FUN_140336820`: no faction call among their callees; the start's one branch
  compares a hand with the task's target): a player-faction character's run starts, hops and ends as an NPC's (Meitou: its fight ends at once, not by the player's Stop); what
  differs is the desire, slot 55's player-faction branch (`FUN_1407916d0`, a player faction: 0 while either arm works, while it shoots a target not down, or
  with a hip weapon of a skill category other than 3, 6, 8; `AiSystem.PlayerSideRunDesire` for a player-faction mind's goal 35, such as an obeying slave's of its
  master's Slave list; its vetoes alone, `PlayerSideRowRunDesire`, for its 35 under 32). Meitou plans 32 with the original's search (`SelfPreservation.Choose`: the nodes 13, 35, 234, then 4, 262 and 146 with these g and h, first of equals; rows 4 and 262 by `SelfPreservation.MeleeDesire` / `ShootDesire`), so a character without a loaded crossbow attacked from within 181.7 (none within 40) mans the turret 234's finder takes (`AiSystem.GuardTurretPick`: the status town's turrets in the zone cells round it, only those inside or mounted on its Ownerships' home building when it has one, `AiSystem.OwnershipsHome`: its squad's, or for the player's faction [the player's home](factions-squads-towns.md#the-players-home); none manned by another or held by a squad mate; an NPC takes the nearest, a player-faction character the pick over its sensed enemies, `AiSystem.PlayerTurretPick`, its random draw from the tick's seeded roll); a serial step in slot order claims it for one squad member (`AiSystem.ClaimGuards`, `AiMind.Guard`, hashed), the character runs to its gun (`AiSystem.ActGuardTurret`) and the turret step mans it (`TurretManning.GuardPost`). 146's cut reads the nearest enemy's squared distance (`SenseBlock.NearestEnemy`). In a town the candidates are its turret buildings; in a player town the placed turrets (`PlacedTurrets`: finished, standing, of that town, a loaded one that names no town taking the nearest player town whose radius holds it), whose container is the building each stands in, else the one it is mounted on (`BuildSite.Container`: `Parent`, else a loaded turret's saved `mounted` handle, `MountedOn`; **Verified** on a save: every wall turret names its wall, and with a wall as the home only that wall's turrets are offered), manned with the machine's power and the building's research as the player's turret job mans them. A player-faction character with Ranged on and a loaded crossbow shoots instead (262 comes before 234's 146 among equals), and one with a turret job and Ranged off fights (4 likewise), unless it already mans a gun (146 is then worth 2); with Ranged alone a turret farther than 250 is cut. **Observed** in a headless run on a save with two outposts: a player character without a crossbow, Ranged on, set down inside the walls with hostiles ordered to attack it from outside took the plan, ran to the scored wall turret and manned it. Meitou makes the plan again at a replan while the goal is held, and the finder then picks again. Not modelled: the locked-gate zero of 60, standing up first for a character staying low. An NPC without a mind (no squad, or until its next package
  cadence) has no 32 and does not answer: every character has goals in the original.
  - **Timing**: the original replans an attacked character whose fight is off (`underMeleeAttack` `FUN_140999f00`, the shot handler `FUN_140999d50`) and chooses at its next AI update
    (`FUN_1405112b0`, **Verified**: its sense pass `FUN_14085a8d0` runs first, so the threats list is current, then the task system's update `FUN_140511130`), 8 characters a frame in turn
    ([game loop](game-loop.md#the-character-update-budget)). Meitou: the alert (tick T) puts the attacker on the threats list at once (`AggroSystem.Force`) and asks the NPC to think; it thinks
    at T+1 and its fight starts at T+2. A landed blow or bolt with its fight off asks again the same way (`CombatSystem.HitReplan`), so a hit never waits for the next 15-tick
    think.
  - **Shot from afar**: 32's desire is 0 for a threat beyond 181.7 (**Verified**, `FUN_140599d20`), and the shot handler (`FUN_140999d50`, **Verified**: forced sense with the alarm flag,
    sneaking off, TEMP_ENEMY on the shooter, the shooter on the victim's engaged list `FUN_140666e20`, a replan while its fight is off) starts no fight of its own: no "being shot at" state or row
    was found (**Observed**: row 39 is the melee `+0x2b0`, 158 / 159 the same flag and the threats count). So only another goal answers a far shooter: 143 (the finder counts the looker itself,
    whose fight threat is 0.05 with the shooter on its engaged list, and row 13 takes its own attacker at any distance; **Observed**), 16 / 21 / 144 through the TEMP_ENEMY tag when it is sensed,
    15 / 288 in an ally of the one shot (the shot one's fight threat counts the shooter, and row 13 takes a shooter while the shot one is in its gun's range), or 32 once the shooter is within 181.7. An NPC with none of them stands under fire (**Observed**, decompile reading). Meitou: the same (a bowman's fight target counts it as an attacker; a turret's gunner is pushed by each harpoon, `CombatSystem.TurretShotAlert`, [combat](combat.md#fight-lifecycle-and-orders)).
- So a squad with PROTECT goals and no ATTACK goal starts no fight with an idle enemy (**Observed**): e.g. the base `Fog prince squad`
  (`42029-rebirth.mod`, package `fog prince`); its dialogue package `fogman` answers only events 52 and 53 and has no effects. **Verified**
  in the original with the Kenshi harness: in the #935 save a standing player 40-75 from its patrolling squads, and from one spawned with Re_Dev, was
  never attacked over 13 game minutes, while a Fogman of a `fog squad wandering` squad (21, attack enemies and neutrals) attacked it; in a fresh
  Wanderer game a naturally spawned squad's Prince and Heavies 0-150 from the player walked on, by day and by night.
- **Meitou, NPCs** (`AiSystem.Fights.cs`, [AI](../simulation.md#ai)): 16, 21, 144, 34, 143, 15 and 288 are priority-3 goals of the chooser (`TierRungs`), scored like every goal (desire x finder
  factor x weight x crowding, x1.25 for the current one; in their hours). Desires: 16 1 (0 Passive, sneaking outside a fight, prone), 21 / 34 1, 144 0.5, 15 / 288 as above, 143 the same as 15's (its registration's
  desire is AI slot 14 `FUN_140599b90`, which asks 15's finder `FUN_14099ca10` whatever the row, **Verified**; 143's own finder then multiplies); the factor is 1
  with a pick for the attack goals (`AggroSystem.FindFoe`: the looker's sensed entries, a player squad's shared sightings among them) and the capped fight threat for the protect
  goals, whose pick is row 13's attacker (none: the goal fails). Engine gates: a character that cannot fight, crawls, runs away under Self preservation or mans a turret wants none. One whose
  lists hold no combat goal starts no fight and joins none: it only fights back when attacked (32 in the same chooser). Nothing else starts an NPC's fight on sight or pulls a mate in.
  - **Minds** (**Observed**, by reading `AiSystem.MindAndCrowd`): every non-player squad has a blackboard and full minds, a platoon a code mod holds (`HoldPlatoon`, off screen only) and one whose template
    lists no AI packages included (empty role lists: 14, 32 and its own lists only, [squads without packages](factions-squads-towns.md#squads-without-packages)). A mind dropped by trade,
    recruitment, capture or storage is made again at the next schedule step (`AiSystem.NewMinds`, for a squad with a board); meanwhile, and for an NPC with no squad (scripted worlds only), there is no mind.
  - **In the fight** (`AiSystem.InFight`): the fight a goal started is the AI's own (`AiMind.FightFrom`), and its fighter thinks in it as anyone does. The current combat goal is kept while it is not
    done (the plan step above): an attack goal while its senses count an enemy (`numEnemies`, 16's effect; the same taken for 21, 144 and 34) or its finder picks one, a protect goal while
    its finder values someone above 0 (143 counts its own fight, the 0.01 floor), row 13 not asked again; another combat goal chosen in the AI's own fight starts its plan's first task over it: the fight on its finder's pick unless that is the fight's task target, or the move to a pick beyond 50 m (`FightOver`, [leaving a fight](combat.md#leaving-a-fight)); in a fight the AI did not start it only becomes the fight's goal. The AI's own fight ends when its target choice finds no one, and the next think plans its goal afresh (the same link).
    No fight goal commits, so a goal of a higher score takes the fighter out: the serial step ends the fight (`AiSystem.LeaveFights`) and the next tick acts the goal out. Engine choice: a
    fighter also thinks on the 15-tick cadence, where the original only replans on triggers and lets the plan step end the goal.
  - **Over the engine's tasks** (`AiSystem.ActOverEngineTask`, [AI](../simulation.md#ai)): an NPC on a task an engine system runs still runs the full ladder (the original's chooser
    has no task test, `FUN_140510ef0`); a combat goal or 32 takes it over by its fight or run (a fight's start ends the task through its handler: `FirstAidSystem` lets the patient
    go, `TownDutySystem` waits and walks on, `CaptiveSystem` gives the job up); a run's goal (32 on its step 35, a goal 35) becomes the current one at once, as the chooser
    installs a goal with its plan's task, so the run is that goal's from its first tick (`AiSystem.Install`, `FleeSystem.FlightGoes`); in a fight the AI did not start the winner becomes the fight's goal and any other leaves it; a
    treatment yields to any winner. Nothing for one fleeing, carried or down.
  - **Same-tick starts** (`AiSystem.SendFights`): the original's choosers run one after another and a fight's start puts the fighter on its target's engaged list at once, which the next
    chooser's target score counts (`FUN_14059e300`: minus manliness per attacker; **Observed**). Meitou's thinks read the last tick, so the serial step picks again, in slot order, for a starter
    after the first of the tick, with the fights already started counted as attackers: mates of one sighting spread over the foes.
  - **Triggers** (`AiMind.Replan`, engine stand-ins, the same whatever the goals): a new enemy entry in the senses of an NPC that is free or in its own fight (it and its mates within 2 R), an
    alert (the attacked NPC with its fight off and not getting up, as the original's replan; both squads' mates), a mate's fight start, and the end of the NPC's own fight (the plan finished),
    next to the 15-tick cadence (so an NPC with 15 / 288 that senses an ally's fight weighs it at its next think).

## Town goals

**Observed** (target finders named; TaskData effects lead the planner to the task that acts them out):

- **127 Retreating fast / 128 Retreating** (desire AI slot 56 `FUN_1405a3710`, **Verified**): wanted when the status town `+0x88` is none or not the Ownerships home town (`+0x30`) and the way home is reachable (`FUN_1405a2710`), so a squad with no home town (a slave bought free, a character split off by dialogue: [economy 12](economy.md#12-slaves-prisoners-animals)) wants it wherever it stands (Meitou `AiSystem.AtHomeTown`: a placed home by the status town, an outpost as home by its radius); 0.01 (`DAT_141682ad8`) for a slave (state 1) that is not with the player (`FUN_140856bc0`), else 0.5 (`DAT_14167e8d8`). Meitou `AiSystem.GoHomeDesire` (`PlayerRoster.WithHuman`). Further zeros (**Verified**, `FUN_1405a3710`): a character whose faction object has `+0x250` set (`FUN_1407916d0`, a player faction) gets 0 when either arm works (`FUN_140644150`, medical `+0x165` / `+0x166`), when `FUN_1404366b0` holds (its ranged controller `+0x2f0` has its flag `+0x36` set and the hand it names resolves to something not down), or when a weapon-slot item is not of category 3, 6 or 8 (the same veto as row 35 below; the AI plans for no player character in Meitou, so it is not modelled); and any character standing inside town walls (code above 0) whose gate state to code 0 is 3 (all ways out locked) gets 0 (`LockSystem.WallsLocked`). The walk (`Task_GoHomeTown` 128 `FUN_140338970` / `Task_GoHomeTownFast` 127, target `FUN_14033dd70`, speed mode 0 walk / 2 run): the position of the object in its squad's platoon hand `+0xb8` when that is set, else the ownerships' home town waypoint (Town vfunc `0x38` = `getPositionForWaypoint`, the point outside the gates, [factions](factions-squads-towns.md#off-screen-world)), else (no home town) the waypoint of the town `FUN_140997f00` finds: of the town list's towns (`FUN_1409279a0`), the one nearest the character (flat) that the AI's faction (AI vfunc `0x8`, `AI::getFaction`: AI vtable `0x1416fa3e8` slot 1, **Verified** in the exe) owns or lives in (Town vfunc `0x2c0`, [state 95](#statetype-ids)'s town test), else the one farthest from it, whoever's; a random offset round the character only with no town at all. Never a building: Meitou `AiSystem.RetreatPoint` (`TownExit`; `HomelessTown`, placed towns only, player towns left out: engine choice). Meitou's homeless test is `SquadTown.Home` none for an NPC squad (`AiSystem.Homeless`). 127's list A is 95, so where 95 holds it is done ([desire and commitment](#desire-and-commitment)'s results test). **Observed** (Kenshi harness, 1.0.65, #2822's save, which Meitou wrote and which holds no `factions here`): a released captive Shek Warrior of no home town ran from the Waystation to Squin and its goal ended where it stopped, 2440 from Squin's centre (radius 2500), 127 still scoring 0.5 there. The task finds its town once: its start `FUN_140338910` stores the target and its update `FUN_140338970` walks there (**Verified**, decompile). Meitou keeps a homeless squad's in `AiMind.Target` until the walk ends; chosen again at every think, two far corners took turns as the farthest town and Starving Bandits turned round on the spot for good (**Observed**, #3279's save).
- **53 Travelling / 130 Travelling quickly** (`Task_TravelToTargetTown`, **Verified**, registry `FUN_140319a60`): desire AI slot 57, the constant 1.0 (stub
  `LAB_140046371`, shared with 215); 53 achieves state 36 and 130 state 94, both `atDestinationTown` (one evaluator, `FUN_140507610`); 36 is in list B of
  39 and 192, 94 in 36 Patrolling town's, and no other row has either in list A, so 39 and 192 plan 53 and 36 plans 130. The evaluator: true without squad data; the squad's
  town (below, with the home fallback) against the character's status town (`+0x88`, none: false); no town: AI slot 11 (`FUN_1405a2450`) with the row's own target, false
  for one with neither hand nor point, which 39, 192, 36, 53 and 130 all are (their base AI_TASK records' `targeting` is 0, SPECIFIC). State 32 `hasDestinationTown` (`FUN_1405075d0`): the squad's town without the fallback is set
  (no row provides 32). So a squad with no override, campaign or running package has no 32, plans neither travel row and goes home by none; the fallback only lets 36 stroll
  round the home town while it stands in it. Meitou: `SquadTown.Reached`, `SquadTown.Of`.
  39 Wandering trader (desire AI slot 19, 1.0, stub `LAB_1400215ee`; the factory's default `Task_Blank`; registered without the act flag, `+0x14` and `+0x15` set):
  away from the squad's town its plan is `[53, 39]`; in it `[39]` alone, which can run and which the scorer keeps (`+0x14`), but it starts no task (`FUN_14050d540`)
  and the plan ends at once, so a leader whose best goal is still 39 stands in the town. 36's plan `[130, 36]` turns to 36 when 130's list A holds. Meitou: the plan
  steps 53 / 130 are `TownTravel`'s walk (`AiSystem.PlanStep`), 39 alone stands (`AiSystem.ActTravel`).
- **The squad's town** (`FUN_140269cd0`, **Verified**): the override's (`+0x210`) mission town, set or not; else the campaign's target when a town (hand type 0xd) or nest
  (0x55); else the running package's (`+0x48`) mission town, set or not; only with no running package and the caller's flag the platoon's Ownerships home town (`+0x30`).
  What each class's start (vtable `+0x30`) leaves in the mission town: the base start `FUN_1402856c0` the home town when there is one (the base package,
  `Contract_Timed`, `Contract_UntilExSlave`, `RetreatAndRefresh`, both prisoner gatherings, `Contract_UntilOutOfDanger`; occupation, the passing assault and the cannibal
  retreat run it first; occupation (`FUN_140288fe0`) and the passing assault (`FUN_1402900c0`) then the town their leader stands in, when it stands in one); the trader its
  drawn town (`FUN_140286740`); the patrols none (`FUN_140287060` only stamps the hour); the shippings the platoon's slot-`0x98` hand `+0x60` (`FUN_140287520`); the cannibal
  retreat, when the base start left none, the nearest town of its faction over both town lists (`FUN_140927bb0`), its nearest-nest kind that always (`FUN_140289b50`); the
  bars their bar town (`FUN_1402916b0`); `Contract_HiredAlly` and both base defences the player's town nearest the squad (`FUN_140289490`, `FUN_14028a170`); the war packages
  (`FUN_14028fc80`) the campaign's target hand (campaign vfunc `0xa0` `FUN_1409d4370`: its `+0x48` while `+0x6c` is 0, else none; `+0x6c` is 1 when the target hand is a character, kind 1, set as the instance is made, `StartInvasionData` vfunc 3 `FUN_1409d65e0`, **Verified**; Meitou's campaigns target only towns and nests), with no campaign the home town. Meitou: `SquadTown` (a nest squad's home town is its nest,
  `PopulationSystem.NestSiteOf`).
- **`Task_TravelToTargetTown`** (53 / 130; **Verified**, ctor `FUN_14033ace0`, start `FUN_14033ad80`, update `FUN_14033ae40`, speed functor `FUN_140342a30`; rows 53 and 130
  leave `+0x15` clear, so the base slot 4 calls them finished and their list A ends them on arrival, handing 36's plan `[130, 36]` over to 36):
  - Speed: the ctor's mode is 0 for 53, 1 for 130; the start replaces it with the running package's speed mode (package slot 3, even 4: 4 for the base class, the patrols,
    bars, cannibals at home, prisoner gathering, the trader, occupation, the war base and `Contract_Timed`; 2 for `RetreatAndRefresh`, `GoOutOnPatrol_Running`,
    `Contract_UntilExSlave`, `Contract_UntilOutOfDanger`, the passing assault and the war assaults; 1 for `Contract_HiredAlly`, both base defences, the cannibal retreats and
    the refugee; 0 for both slaver shippings). Each update the functor takes the package's mode when not 4, turns a carrier's 0 (`+0x348`) into 1, takes the platoon's
    `+0xb0` (the template's `force speed`) when not 4, and gives 2 to an escaped slave (the character's slave state, status `+0`, is 2) and to a squad that is not intact
    (`FUN_1407a5be0`). Mode 1 caps at 55, 2 at 999, any other at the mover's walk cap (`+0xc0`). Then, over the traveller's Ownerships hand list (`FUN_1407956a0` `+0x10`:
    the player's ownerships for a player-faction character, else its platoon's, the squad's owned slaves; **Observed**, as for row 15's second loop), each resolved, uncarried (`+0x3d4`) one whose CharStats top speed (Character `+0x450` → `+0x17c`) is below the cap lowers it to 0.9 x that speed (`0x14168a25c`),
    so slavers keep to their slowest slave. The squad's own members are not on an NPC's list (**Verified** with the harness on the original 1.0.65, #1697: a Dust Bandit on 130
    kept its walk cap of 15, mover `+0xbc` = `+0xc0`, while two crawlers of its platoon had top speed 5.0). The cap is the mover's desired speed (`+0xbc`). So under a package of mode 4 both rows walk and a carrier does not jog.
    Meitou: `TownTravel.Speed` over `TownTravel.Ownerships` (`CaptiveSystem.SlavesOf`).
  - Walk: to the squad's town, or the detour once set (`+0x90`, resolved by `FUN_140792980`), through `FUN_1405c68a0`: a town's point is its waypoint (Town vfunc `0x38`,
    `getPosWithinChoppingRange` `FUN_14059bf30`, the town's slot 5 `FUN_1400d1d80` being false for town and nest kinds). Each update it applies the mover's own mode,
    then sets mode 2 (run) while AI `+0xb8` (SensoryData `+0x90`, [perception](perception.md)), the character's own goal aggression (status `+0xac`) or AI `+0xb4`
    (SensoryData `+0x8c`) is above 0 (`DAT_141681b38` 0.0; **Verified**); then it writes the functor's cap into the mover, so the cap stays the functor's whatever the test says. Meitou: the pace is the
    functor's cap (`CharacterCold.PaceCap`) and the test is not asked of a travel (`MoveThreat`).
  - No town (none, or it resolves to nothing): the running package's start (vtable `+0x30`) runs again and the task ends with a replan request (CharBody slot 5
    `FUN_1405c6810`: AITaskSytem `+0x26d`, which the update turns into a replan, [finished tests](#finished-tests)).
  - No path for good (CharMovement `0x50`: path state 3 past the goal-offset retries, [pathfinding](pathfinding.md#walls)) to a town of type 0 (Town `+0xd8` is the TOWN
    record's `type`, read by `FUN_1409353c0`; 0 is a nest or camp) with no detour yet: the detour becomes the nest `FUN_140927ad0` returns, the nearest (X/Z) of the town
    list's second list (the nests, **Observed**), whose faction (vfunc `0x58`) is the character's (AI slot 1), the target left out; none found leaves the detour unset, so the update
    tries again. The time stamped beside it (`+0x88`) has no reader in the class. A detour reached does not end the task (list A tests the squad's town).
  - Otherwise no path (`0x48` false, state 3): `notifyPathImpossible` (`FUN_1405c6840` → `FUN_140796ed0`) puts the town in the character's own `pathFailures`
    (AITaskSytem `+0x218`, 20.0 s; each frame `FUN_14050f0b0` counts it down and, at 0, drops it once the navmesh links the character's polygon to the town's waypoint
    (`FUN_14065db60`), else re-arms 20 s) and calls the override's and the running package's vtable `+0x10` with the town (`FUN_140268a20`); then a replan request and the
    running package's `+0x10` again with an empty hand. `+0x10` is nothing for most classes (`FUN_140285870`), a new start for the trader (`FUN_140286730`, so a new
    town), and for the bars (`FUN_140295990`) a hand moved between their own reservation maps, which hold tables (**Observed**). The map's readers (`isPathImpossible` `FUN_1405b0290`)
    are finders of characters, buildings, furniture and items (**Observed**: none is asked with a town), so the mark changes nothing for travel.
  - Meitou: `TownTravel` (the walk, the functor, both exits, the detour in `AiMind.TravelDetour`; the package calls in the serial step, `AiSystem.RestartPackage`,
    `AiSystem.PathImpossible`; the cap as `CharacterCold.PaceCap`, members in squad order; the town mark is not kept, having no reader; the movement's carrier jog is
    skipped, `MovementSystem.CarriesOutAtWalk`). No path for good is the movement's no path, or a waypoint the navmesh does not reach whose provisional tail
    ([long routes](pathfinding.md)) the walker gave up after its retries (engine choice). A walk Meitou gives up for another reason (blocked, a door) is sent again, as the original's update re-sends its move.
- **129 Approaching fast**: desire AI
  slot 19 (`FUN_140641550`, 1.0; stub `LAB_1400215ee`), so at its target it ties with 215.
- **37 Wandering town** (`FUN_140999a60`): keeps a target that is still a general node; else one building drawn uniformly from the **public**
  buildings of the character's town in the zone it stands in (`FUN_1409fc6c0` over `FUN_1409fbb00`: the zone's building list, Building vfunc 82, which
  returns +0xc8, the `public day` flag, see [locks](locks.md)), then a random node of type 1 (NODE_GENERAL) in it whose owner is unset or the
  character's faction (`FUN_14038c2f0`); none (no public building, or the drawn one has no such node): 0. Effect `atNode`, acted out by 51 Stand at
  node. Vfunc 82 is false for some building kinds (1, 0x22) under a player-side condition.
- **47 general node / 20 Shopkeeper** (`FUN_14099f280` / `FUN_14099e920`): a node of that type in the home building, drawn uniformly at random among those whose owner is unset or accepted by the finder's functor (**Verified**, `FUN_14099f280` / `FUN_14099f1a0`; a kept target is reused while it is still a node; there is no reservation, a node another character stands at is not excluded). Meitou: `AiMind.NodeRoll`, drawn when a goal is taken up anew (`AiSystem.Pick`), a floor sleeper's (175) bed spot stays round robin (going to bed takes the bed search's bed, [locks](locks.md#beds)). Guard posts fall back to general nodes, nothing else falls back (a shopkeeper whose home has no shopkeeper node, or a general-node goal with no general node, gets an empty hand and the factor 1.0; **Verified**, `FUN_14099ec70`, `FUN_14099e920` retries only kind 2 with kind 1). The node kind is the node type alone (`FUN_14038c2f0`): 0 shopkeeper, 1 general, 2 guard post, 3 turret, 4 use, 5 light; the record name plays no part (**Observed** that +0xf0 is the node type; base data: only 'Node Defensive Position', 'Node Use' and 'Node Light Mount' are types 3, 4 and 5). Meitou `TownBuildings.NodeKind` (types 3 to 5 are `HomeSpotKind.Other`, a bar or throne name giving the engine's stand-ins). **255 Reigning** (`FUN_1408cbd50`): a BuildingFinder_SpecialFunction_Indoors of mask 0x1000000 (BF_THRONE, function 24) with an empty hand picks a throne furniture and returns 0 when it finds none, else 1.0 (`DAT_14167c308`); a hand already set returns 1.0 at once (**Verified**, decompile); so with no throne the goal has desire 0, and with one its leader scores it 1.0 x the goal's weight. Meitou sits it on a `ThroneSeat` through the sitting-around claims (`ClaimSitting`, the same town and owner gates as 275). A node marker faces along its local −X: for 784 of 990 shopkeeper nodes in base-game town interiors,
  yaw − 90° points at the nearest Shop Counter's side the node stands on (**Verified**, layouts placed by `TownBuildings`, compared with each counter's
  yaw; the rest are corner or odd-angled counters). The engine turns a character arriving at a node that way.
- **Watching from a node** (`Task_StandAtNode`, row 51, the step goal 20 and the node goals plan; update slot 2 `FUN_140354b90` ->
  `FUN_14034d7c0`, **Verified** decompile): on every update at a node of type 0 (shopkeeper) or 2 (guard post) the character looks at the first
  entry of its sense list passing the tag filter `FUN_140853960(6, 0x688)` ([sense tags](perception.md#sense-tags-who-is-an-enemy): neutral or
  enemy; not down, NPC class 1 / 2, imprisoned or of its own faction), at the character's place now when the entry's `+0x39` byte is set, else
  the entry's place; with none, and at other node types always, it faces the node's orientation (`+0xc0`, CharMovement vfunc 0x30). The look
  (Character vfunc 0x3b0 `FUN_1405c9e70` with flag 0) first asks the AnimationClass (`+0x448`, vfunc 0xb8): `AnimationClassHuman`
  (`FUN_1405b8430`) turns the head with the `head turning` clip (ANIMATION `12610-animation.mod`) while the place is within ±90° of the
  movement heading and reports done; past that, or without the clip, the body turns to it (CharMovement vfunc 0x38, only while not moving,
  `+0x24`); the base AnimationClass reports done, so a non-human never turns. Meitou: `AiSystem.Watch` (entries in slot order, the original's
  list is a hash container's; the head turn is not simulated, so the body keeps its heading within 90°). It decides whom the barman can see:
  before it a player character behind him was out of view and never greeted.
- **38 / 268 Static guard, 157 Static town guard** (**Verified**, disassembly of 1.0.65; names from KenshiLib `AI.h`, whose RVAs are
  0x17b0 lower): 38 `findGuardNodeForBuilding_inOrOut` and 268 `_indoorOnly` call `findGuardNodeForBuilding_nearestPlayer(out,
  indoorsOnly)` (`FUN_14099edd0`); 157 is `findGuardNodeForTown` (`FUN_14099f1a0`).
  - **nearestPlayer**: when the home building (`StateBroadcastData` +0x48) has designation (`Building` +0xc4) BD_SHOP, BD_BAR or
    BD_HQ, is public (vfunc 0x290 `isPublic`) and the character's faction is real (`notARealFaction` +0x1d0 clear), it draws one
    of the characters it senses that stand inside the home (vfunc 0x1d8, the building hand, equal to the home's: **Verified**, see
    above) and takes the home's guard post nearest them (`FUN_14038ab50`, **Verified**, 1.0.68 disassembly: skips any node whose holder handle
    at `+0xf8`/`+0x100` is non-null `!= 0xb` and not equal to the caller's handle): factor 1, 0 when none is available (**Verified**,
    `FUN_14099edd0` returns 0 directly on null from `FUN_14038ab50`, without falling back to general nodes or 0.5).
    Otherwise, or with nobody drawn: `AI::findNode(NODE_GUARD_POST, home only, indoorsOnly)`, factor 0.5 whatever it finds.
  - **findGuardNodeForTown**: keeps a current target that is still a node, else `findNode(NODE_GUARD_POST, false, false)`; factor
    1 whatever it finds.
  - **`AI::findNode`** (`FUN_14099e920`): keeps the character's current node of the type while it is free or the character's (home
    only: still in the home). Home only: a random node of the type in the home held by no one or by the character (`FUN_14038c2f0`, the
    same holder test as the town draw below, **Verified**); for a guard post, outside indoorsOnly and when it found fewer than two,
    also the town list's nodes whose building (`+0xd0`) is the home: its doors' node pairs ([bar squads](factions-squads-towns.md)). Then a general node (guard posts only); nothing more. Not home only (157): a uniform draw (`FUN_14038b000`) over the node manager's list for the character's town (+0x50), of the nodes held
    by no one (holder type 11, null) or by the character; no type test. That list holds only the posts made off ordinary doors (below, "Gate
    posts"): the door setup's `FUN_14038b650` is its only writer, and a layout's nodes are filed under their building (`FUN_14038a2e0`), never
    there (**Verified**, every reader and writer of `+0x50` in the 1.0.68 decompile), so 157 stands outside a town building's door, never at a
    node inside one. The home's list is the node manager's map entry for the home's hand (`FUN_140398910`), where each node is filed under its building (`FUN_14038a2e0`, the parent the object factory `FUN_14057c860` gives it); with no home it is the null hand's entry, which no level node fills (none is placed outside a building: 0 of the merged load order's 11708 level buildings is a node record, **Verified** by a survey), so a character with no home building finds nothing (**Verified**). A found node is registered with the node manager
    (`FUN_14038a5a0`). None found: a null target, with which the plan cannot run ([planner](#planner), Can run, **Observed**).
  - **Observed** (a local probe's state 0.5 live check, Rebirth Gate Guards, N = 1): the 38 holders of each Defensive Gate II stand on
    3 or 4 guard posts of that gate, 60 to 120 from its centre, often two members on one post (or two close ones: the home search
    above holds a post for one character); no layout in the data has such nodes.
  - **Gate posts** (**Verified**, `FUN_14038b650` disassembly and constants, called only by the door setup `FUN_14029cc90`): a gate's
    guard posts are made at run time, `n-guardpost` nodes (`1186-gamedata.base`) off its door's points A (`+0x3bc`, outer) and B (`+0x3c8`)
    ([door markers](pathfinding.md#gate-codes)): from A + (A − B) × 1.1 (48 from the leaf) shifted along cross(B → A, up) by +19, then
    −38, then, for a door whose vfunc `0x3d8` answers a building (`DoorStuff` forwards it to its building `+0x368`; `GatewayBuilding`
    answers itself, other buildings null), −15 and +68: four posts at ±19 and ±34, two for any other door. Each stands on the first hit
    of a ray down from 10,100 above (`FUN_1409b3e10`, mask `0x204`) and faces B → A (the node's −X turned onto that way). A gateway's posts
    go into the gate's own list (the node manager's building map, `FUN_140398910`), the others' into the town list (`+0x50`); none is made
    when a node of that list lies within 1.0 of the first. So the home search of a gate's residents reads them and 157's town draw and the
    bar squads' do not. The door setup fails until the door's physics
    body exists, and a per-frame world update (`FUN_1404cdad0`) retries the pending gates, so a gate has no posts until its area has
    loaded. A gate member that thinks before then finds no post: 38 cannot run and 157 wins, then holds through its commitment
    (**Observed**: after a save load in the original, three of the five Rebirth gate squads start on 157; the original's snapshots
    hold 54 characters for the first 132 s, 128 from 198 s). Meitou has every building at load, so its gate members start on 38: the
    start depends on the original's loading, not on a rule.
    The 157 holders walk to posts across the town, up to about 1400 away.
  - **Holding a node** (**Verified**, decompile): `Task_StandAtNode`'s update (vtable slot 2, `FUN_140354b90`) writes the character as the
    node's holder (`+0xf8`/`+0x100`), or, when another character holds it, sets the task's failed flag (`+0x26d`, `FUN_14001953d`); its end
    (slot 3, `FUN_140354d30`) clears a holder that is the character. The finders choose without holding, so a node is held only by the one
    standing at it, and several walkers may pick one node: the first there holds it and the others' goal fails.
    **Observed** (harness, the Scraphouse's Skeleton squad, 21 members, with the player's squad of 10 inside, about 2 game hours): walking
    to a post runs a move task; `Task_StandAtNode` starts within about 10 of the post, and a guard whose post is held goes Aimless about 25
    frames later, then takes 38 again after 0.0 to 0.08 h at the post nearest a new stranger. Holders keep a post for 0.1 to 0.6 h, the
    commitment, then go Aimless and choose again. Most of the squad keeps walking between posts, often 6 or 7 at one post at once.
  - **Towns without door posts** (**Observed**, harness, 1.0.65, the Hive Village at -109295, 10387 in Vain, whose buildings have no doors;
    midday and morning, 24 soldiers): 157 was never a soldier's goal, though `Guard town` lists it; they patrolled on 36.
  - Meitou: 157 holds a guard post of its town, or keeps the gate post a gate member held on 38, as findGuardNodeForTown keeps a current
    node ([simulation](../simulation.md#ai)), and finds nothing when the town has no free one; 38 and 268
    choose a guard post nobody stands on (for 38, with fewer than two free in the home,
    also one off its doors; falling back to a general node when every guard post is held) on the package cadence and keep it while the goal
    runs, and hold it once within the arrival reach of it while nobody else does; one that arrives at a held post loses it and its goal
    ends (`TownPlaceClaims.ClaimHomeGuardPosts`, `AiMind.HomeGuardHeld`,
    `AiMind.HomeGuardPostLost`). `AiSystem.NodeGoalFindsNothing` refuses the plan when every guard and general node is held, and
    `AiSystem.GuardFactor` returns 0 when a stranger is inside the home and every guard post is held by others; a gate member holds one of
    its gate's four (`AiSystem.GatePosts`, held as the home search holds them, `TownPlaceClaims.ClaimGatePosts`), and a member with no home building finds nothing (`AiSystem.NodeGoalFindsNothing`, also for 20 and 47).
- **118 Shopping** (`FUN_1409997f0`, **Verified**): a shop of the town selling an item on the character's shopping list (`FUN_1409fc070`), else, only when the faction of the
  shopper's town has no player flag (`+0x250` clear; the list loop runs first and a hit skips this test), a random building (`FUN_1409fc1b0`): a town of the player's faction gets
  no random shopping, only list hits; none found: 0. The goal's target is not the building but a shop counter in it: when the picked building has an interior, one of the
  interior's function 9 (BF_SHOP) pieces, drawn uniformly at random (`FUN_14054d8f0`, whatever each one stocks), with factor 1; the building itself, with factor 0.4, only when it
  holds none (**Verified**, `FUN_1409997f0` decompile). Then 119 (`Task_Shopping`) at it. The town is the AI status town (`+0x88`), and with none the finder returns 0 (**Verified**, disassembly: the null test at `0x140999868` jumps to the zero return), so a shopper shops only in the town it stands in: one standing in an outpost shops there, and one away from every town does not want to shop. Both finders scan every loaded zone's
  BF_SHELL_WITH_INTERIOR buildings; the random one keeps those of the character's town that are public (Building vfunc 82, the `public day`
  flag), the list one those that are shops (vfunc 87, `Building::isAShop`) and stock the item. `isAShop` (`FUN_1409986e0`, **Observed**, disassembly) is true for
  a shell with an interior designated a shop by its residents and public; for a building whose own function is 9 (BF_SHOP); and for a building with an interior
  owned by a faction with the player flag, holding a function 9 piece, and public, no residents needed. So a house the player owns in a town, set public with a
  Shop Counter built inside, draws the town's shoppers (**Verified** in 1.0.68: a Squin townsperson bought from such a counter in a bought house).
  No faction, membership or hostility test (**Observed**, decompile), so a guild's public home with a counter (the Hub's Thieves Guild
  Watchtower, `public day` true) draws the town's shoppers.
  - **Shopping list** (**Verified**, `FUN_1409a05b0`, made with the AI by `FUN_1409a1010`; not saved): from the CHARACTER record's `shopping` list (73 base
    records; ITEM, v0 wanted count, v1 percent chance, v2 pass). Entries hold the item's `item function` (0 = Water is valid), not the item. Passes 0, 1, 2 ...
    each walk the record in order and take the entries whose v2 is the pass; the list ends at the first pass with no entry (base data: v2 is 0 for 216 entries,
    1 for 14). An entry is kept when a roll of 0..100 inclusive is not above v1. A record with **no** `shopping` entries gets three independent 50 %
    entries of 1 unit each: function 3 (food), 8 (Cactus Rum), 1 (first aid kit). A record whose rolls all fail gets none and never shops.
  - **Desire** (`FUN_140999620` / `FUN_140998fa0`): 1 while some entry has done < wanted, else 0. `done` goes back to 0 when the game clock's day counter
    (`DAT_1421303d0`+8; the hour is +0) differs from the list's and the hour is above 7 (`FUN_140998e40`, called by the desire, the finder and
    `FUN_1409995f0`), and when the buyer's town differs from the one the list last bought in (`FUN_140998da0`, called by the buy step). `FUN_140998fa0` has a
    second reset at every desire evaluation: both the list's last town (`+0x30`) and the AI status town (`+0x88`) set and different resets the done counts and records the day, as the day's reset does (**Verified**, `FUN_140998e40`; Meitou `ShoppingList.Pending` with the board's town, or the outpost the shopper stands in), so a shopper that finished in one town wants to shop in the next the same day.
    counter (1 at a new game, `FUN_14036cb80`) is **Observed**.
  - **Finder**: the entries in order, skipping those done; the first with a shop of the town stocking that function wins (a random one of them), else the
    random public building. A shop stocks a function when a function 9 piece (a shop counter) in it holds an item with that `item function` (`FUN_14054add0`).
  - **Buying** (`FUN_1409a14b0`, from `Task_Shopping` 119; **Verified**): `Task_Shopping` (start `FUN_14033a4c0`, update `FUN_140337d00`; the planner gives 119 the precondition `isAtLocation`, so
    it starts on arrival: at a counter within its use range (40 for the three base counters) of the nearest use node, twice that once stopped, and on its floor, [work distance](buildings-production.md#work-distance); so
    height counts) takes the target when it is a function 9 piece, else the counter nearest the shopper (3D distance) in the target building's interior, and with none ends at once as impossible, nothing bought
    (**Verified**, both decompiles). While the shopper stands it is turned to that counter on every update. It holds a timer of 1.0 s, counts it down each update and calls the buy step when it is at or below 0; a sale resets it to 1.0. So the first unit is bought a second after
    arrival, then one a second. The step sells from every function 9 piece of the counter's building, not only the one the shopper stands at (**Verified**, `FUN_1409a14b0` gathers them from the counter's interior): it takes the first open entry whose function some seller in the building has an item of (a function with none is set aside for the call), a random such item, and adds 1 to
    `done` **before the sale**, so a buyer who cannot pay ("I can't afford that.") or has no room still uses the unit up. A failed sale tries again at once while that entry has units left (a new random item
    each time, so a broke buyer uses an entry's whole count in one call), then the next open entry not set aside; the call returns 1 after the first sale. A call that returns 0 ends the task: finished
    (`FUN_1400522c0`) if it had bought before, else impossible (`FUN_14001953d`, **Observed**: the AI re-plans). The sale `FUN_14074a630` (price,
    purse, what happens to the item) is in [economy](economy.md#npc-purchases).
  - Meitou (`ShoppingList`, `AiSystem.ShopFor`, `AiSystem.ShopVisit`, `AiSystem.ActShop`, `AiSystem.BuyForShoppers`, `NpcTrade`): the list, the desire, the daily and town resets and the stock-based pick (stock read from the shop counters of a building, by item
    function, `TownFixture.SellsToShoppers`; its other stock containers and a trader's carried stock are not looked at, as `FUN_14054add0` does not). Arrival starts the timer (`AiMind.NextBuyTick`, hashed, not saved); a serial step in slot
    order buys one unit per second with the rules above (`AiSystem.BuyOnce`), moving the cats between the squads' purses and taking the unit out of the stock. A call that buys nothing ends the visit (target and shop
    forgotten, so the next think picks a shop again). A public town building the player owns, with an interior and a complete shop counter the player built in
    it, is a shop of its town; that counter's goods are on sale and the cats go to the player's purse (`PlayerShops`). The town is the shopper's status town (`CharacterCold.StatusTown`, worked out from where it stands for a character that holds none, so one the status pass has not reached shops too), as the goal's status town read gives, so a squad stopped in another town shops there and none walks home to shop (`AiSystem.ShopTown`). In an outpost: a complete building the player built in that outpost, set public, with a complete shop counter the player built inside, is a shop of the outpost (`TownPlaceIndex.OutpostShops`), with no random pick; a shopper of the player's faction (an autonomous squad) is left out and keeps its squad's town (engine choice). The fallback is a random public building of the town with an interior that is not a wall or ruin (`TownPlaces.Public`; the original's set, the buildings of class SHELL_WITH_INTERIOR with function id 19, is not read from data: **Observed**), not in a town of the player's faction (`AiSystem.RandomShopping`). The desire is the finder's factor (**Verified**): 1 when the picked building holds a shop counter (the town's own or one a player built in it, `AiSystem.CountersIn`), 0.4 (`ShopNoCounterFactor`) for one without, 0 when none is found or nothing is left on the list. In every shop, a town's or a player's, the shopper walks to one of the building's counters, drawn at random, as the town errands walk to a store (`TownDutySystem.StoreSpot`, `AtStore`: its use node on its own floor and from its own room, within its use range), stands there facing it and buys. A building without a counter is walked to within 30 of its origin on any floor, where the buy step finds no seller and the visit ends.
- **214 Relaxing** (`FUN_140998d10`): the current package's own target (package vfunc 1); none: 0. Effect `IS_WORKING`, acted out by 87 Operating
  machine, i.e. using furniture there; with no free one the plan fails and another goal wins. At an outdoor table (below) that is operating the
  piece itself, at its functionality's clip (Meitou: [bar packages](../simulation.md#ai)).
- **Hang-around-bar package** (`Package_HangAroundBar`, start vfunc 6; **Observed** unless marked): its town (`FUN_1402916b0`, **Verified**) is the
  leader's status town (platoon vfunc `0x70` `FUN_140793ad0` -> character vfunc `0x70` `FUN_1405e1ed0` `+0x1a0` -> `+0x88`, which includes placed
  towns, player outposts and nests), else its home town (platoon vfunc `0x98` `+0x30`), else the nearest town of a faction not hostile to it (`FUN_140927f10`, type
  2 `TOWN`, then type 0). The start (`FUN_1402932d0`, **Verified**) stores that town as the mission town, which 36 Patrolling town reads; table search runs only while that town's zone is loaded. The town's buildings of designation 3 (BD_BAR, the residents' template's `building designation`;
  town vfunc `0x2d0`) are scanned cyclically from a random one; the first with a free **table** wins, that table is reserved for the squad in a
  global table→squad map (`DAT_14212ddb8`) and becomes the package's target; all bars full: no target.
  - The start needs the platoon's squad object (+0x1d8, null while unloaded) and the town's zone loaded, and sets the started flag (+0x150)
    only then; the target query (vfunc 1, `FUN_140293ea0`, what 214 Relaxing asks) runs the start first while that flag is clear (**Verified**,
    decompile).
  - **Observed** (KH 1.0.65, four runs of one Hub save from 10:20): the Hub's five bar squads (Mercenary guild, two Drifters recruit squads,
    Bar thugs, Hound Pacifier) all relax at the Storm House's tables for 3 hours, while seven `hub squatters` squads (package `Squatters`,
    signal 17, no 214 goal) block none of them. Meitou: a bar-class package takes a table at its start only when a goal of it is 214
    (`AiSystem.Rules.AsksForTable`; engine reading of the lazy start), so a package without one holds none and keeps its home. A squad away from its town whose bar town's zone is not loaded takes no table at the start and takes one on the package cadence once the zone is loaded (`Blackboard.BarWaits`, `AiSystem.Rules.RetryTable`), as the start above needs the zone: until then no member relaxes (a squad with no town starts the package only when it is its lone first one: [can start](ai.md#package-classes); a town's own squad is only in the world with its town; the wait is worked out again when the package starts at a load). Meitou's bar town (`SquadTown.BarTown`) is also the package's mission town, which 36 Patrolling town strolls round: the home town, a nest included, so Bandit Raiders that stopped in a foreign bar town walk back to their nest and leave it (#2213); else the town the squad stands in (`Blackboard.InTown`, placed town, player outpost or nest), so a homeless caravan stopped in a foreign town sits in its bar and one stopped in a public outpost or nest patrols there instead of standing idle (#3156); else the town its package's start found (`SquadTown.StartBarTown`), so a homeless caravan loaded in the wild walks to the nearest town of a faction not hostile to it (#3583); a loaded squad's saved mission town goes over it ([platoon blackboard](../formats/save.md#platoon-blackboard)).
  - The table search (`FUN_140292de0`, **Verified** by disassembly) asks the town (vfunc 0x2c8, `FUN_1409fc540`) for its furniture through a filter
    (vfunc 5 `FUN_1408ca670`). It keeps a piece:
    - of the package's town, and of a faction not hostile to the platoon's (`FUN_1406b26d0`);
    - inside the bar when there is one (`isIndoors`, vfunc 0x1d8);
    - **indoors for the normal kind, outdoors for the outdoors kind** (package flag +0x151, BarOutdoors);
    - of function 16 BF_TABLE, 11 BF_CORPSE_DISPOSAL or 4 BF_REFINERY. A refinery passes only when the object of its vfunc 0x300 has 13 at
      +0x3f8. A table or corpse disposal inside a building needs that building to be the bar, public (vfunc 0x290), or
      to pass an owner test.
  - With no bar the search then drops every piece inside a building. With its flag set it drops the pieces in the table→squad map, the only
    reservation it reads.
  - So a town without a bar gives the normal kind (signal 17) no table: its filter keeps indoor pieces, and the no-bar pass drops them. Only the
    outdoors kind (26) takes a free outdoor table. A bar holds as many visiting squads as it has free tables.
  - **Observed** (a local probe's state 0.5 live check, N = 1): a Holy Prisoner Caravan on signal 17 in Rebirth, which has no bar, shops all hour
    and never relaxes.
- **36 Patrolling town** (`Task_PatrolTown` slots 1-3 `FUN_140336370` / `FUN_1403364b0` / `FUN_1403365b0`, **Verified** by the decompile and the `FUN_1405c6b30` mover; row 36 has no finder or
  effect, registration in `FUN_140319a60`, and no commitment). The slots get the character's `CharBody` (the task driver, `CharBody` slot 1 `FUN_1405c6d20`, calls the task's slot 2 with it),
  whose vfunc `0x48` is the character (`FUN_1406210d0`) and `0x40` a constant true (`FUN_1406210c0`; no class overrides it), so the town branch always runs (an earlier reading of `0x40` as a target
  test was wrong). Start and update (the update only when the mover reports idle, reached or failed; resume's mode 2 sends nothing) give the mover the platoon's town hand (`FUN_140269cd0` with the
  home fallback: the override's mission town; else the campaign's target when a town or nest; else the running package's mission town, set or not; only with no
  running package the Ownerships home town; resolved by `FUN_1409f9100`, which takes a hand of type 13 TOWN or 85, a nest's (**Verified** by the decompile), so a nest squad patrols round its nest (that a nest platoon's Ownerships home is its nest is inferred from its save `hometown`, **Observed**); Meitou `AiSystem.PatrolArea` via `PopulationSystem.NestOf`, #771). With a town the move is an area order on the town's position with scatter
  max(500, 0.5 x the town's radius, Town vfunc 84); with none, on the character's own position with scatter 1250 (`DAT_1416f190c`). `setPatrolInput` draws the destination within ±scatter/2 in
  X and Z (redraws: [patrol moves](factions-squads-towns.md#off-screen-world)). So a resident strolls within ±625 of a Town's centre (±250 for a Village), after its list B is met (`atDestinationTown`).
  Meitou (`AiSystem.PatrolArea`, `PatrolPoint`): the squad's town (`SquadTown.Of` with the fallback), else the own position; the first of 10 draws on
  walkable ground that passes the building test of the [patrol draws](factions-squads-towns.md#off-screen-world), a new draw each time a walk is over.
  **Observed** (headless, #370 save, The Hub): before, residents on 36 drifted to 2479 from the centre; after 3000 ticks they end 248-556 from it.
- Building layouts' `is bar` / `is shop` are 0 on every exterior layout of the base game and mods checked (2 interior layouts set `is bar`, 9 `is shop`),
  so they do not mark bars and shops (**Verified** over the merged `interiors.level`).
- **43 Staying home** (`FUN_1408cbc00`): furniture in the home whose BuildingFunction is in mask 0x2049a (bits MINE, RESEARCH, REFINERY, TRAINING,
  CRAFTING, CHAIR; reading the mask as bits is **Observed**). Both it and 275 lead to 221 (pretend operating).
  **Verified** (decompile 2026-11-03): with no target set the finder lists the home interior's buildings that pass the mask (`FUN_1408cbad0`), returns the factor 0 (goal not wanted) when none
  passes and otherwise draws one at random (`FUN_1409fb020`; no claim test in this finder); a target already set gives 1.0. The scorer clears the
  target of every candidate that is not the current goal (`FUN_14050df10`, **Verified**), so a resident not on 43 draws again each time it thinks;
  Meitou draws again at each package cadence while 43 is not the member's current goal or after its task commitment ends (`TownPlaceClaims.ClaimSeat`, `AiMind.RedrawStaySeat`, the roll keyed by the tick).
  The home is the squad's own building, also under a bar package (**Observed**, 1.0.65, three runs of one Hub save, 10:20 to 13:20: the `hub squatters`, package
  `Squatters` of signal 17, stay at their ruins' campfires and stools, within 120 of where they started), and the furniture its residents' nest stood round it counts
  ([zones](../formats/zones.md#nest-debris-and-loot); a ruin has no interior of its own). Meitou: `HomeSpotKind.Chair` (spots), `Training` and `Workstation`
  (MINE, RESEARCH, REFINERY, CRAFTING pieces of the interior layout; `TownBuilding.Furniture`), then the nest's pieces (`NestBuildings.FurnitureOf`), of `Blackboard.OwnHome`
  are the candidates; the desire is 1 for a member that claimed a free piece and can reach it (`Blackboard.StaySeatClaims`), else 0, so
  squadmates left without one take another goal rather than stand idle on the home's origin (#2498; an engine choice beside the distinct claims), members draw a free
  piece at random (`FreeFurniture`; distinct pieces per member is the engine's claim, **Observed**), sit on a chair, stand at a dummy, or stand at a workstation facing it at the machine's work clip and
  hunger rate (`PretendOperate`: 221's look). At a dummy or workstation it stands as 87's town workers do ([work
  distance](buildings-production.md#work-distance), `AiSystem.AtPiece`, and `PlanContext.At` uses the same reach for a claimed pretended piece so
  the walk step ends when `AtPiece` stops): within the piece's `use range` of its nearest use node, else its origin, with no house wall
  between, not on the origin (#1151: a camp's residents cooked standing in the campfire); one back from its town's time unloaded is put that far from it.
  A walk that ends out of that reach or on another floor has failed, as a walk to a chair has (`AiSystem.InReach`), and three failed walks give the piece up (#4293: a
  thief whose walk ended one level below its training dummy trained under it).
  **Observed** (headless, #1151 save, Rebel Base): a Holy Nation Outlaws resident at the camp's Campfire (`use range` 15, no use node) stands 14.8 from it, 1.7 before.
  A mod's `use range` widens the reach as it is: **Observed** (headless, #2182's feedback save, Universal Wasteland Expansion squatters at Newwworld's ruined
  Longhouse), `LargerUseRanges.mod` sets the Campfire functionality's (`42330-rebirth.mod`) to 255, so a resident 151 from its campfire's marker plans 221
  with no walk and pretend-operates from there (the update below turns it to the piece and moves it nowhere). 221 runs `Task_OperateMachine`'s update there (**Verified**, `FUN_14035bc90`: `tryOperate`, then
  the operating XP `FUN_1408c7250` for any function but 7, then the building's work step, slot `0x4b0`), so the resident gains the piece's operating
  XP and at a dummy its training; at a workstation Meitou runs `TownOperate` on the layout object's own machine (`ProductionSystem.HomePretenders`,
  [layout objects](buildings-production.md#npc-town-machines)), so a refinery's step draws its inputs into its output and a
  hydroponic farm's harvests; a research or crafting piece's step makes nothing for an NPC owner (no player flag, no queued craft).
  A piece without power gives 221 no plan: its list B needs 93 and no row provides it, so once the resident is home (18) the goal has no plan
  and another wins (**Verified**, the row table). Meitou: the claim marks such a piece (`Blackboard.UnpoweredSeats`, `TownPlaceClaims.Claim`),
  93 on the seat target reads it, and the resident walks home instead of to the piece (`AiSystem.Adopt`); at home 43 has no plan, and the next
  choice once its commitment ends takes another goal. **Observed** (headless, an unmodded save): a Reaver Camp Neophyte (no generator) whose claimed
  workstation draws power stands at home under 43, then patrols the town; none stands at such a piece.
  **Observed** (headless, a Hive Village of the base data): the Worker Drones staying home operate their hut's tanning bench, campfire and other
  refineries; with empty inputs nothing is made.
- **275 Sitting around** (`FUN_1408caf00`; the registration's finder thunk `LAB_1400061db` is not in the RE files, so the row link is **Observed**; the rest **Verified** by decompile):
  - Gate: 0 (not wanted, no target) when the character is in no town location (character vfunc `0x78`). A non-player-faction character (faction `+0x250` clear) needs that town to
    be its squad's home town (Ownerships `+0x30`) or owned by the squad's faction (`FUN_140621390`); a player-faction one needs a town owned by a player faction, with no home test.
  - Scan (only with no target yet; one already set keeps factor 1): the town's own furniture (Town vfunc `0x2c8` `FUN_1408d10f0`: the buildings of the town's registered zones
    whose town it is; not a 3x3 round the character) of mask 0x1020080 (TRAINING, CHAIR, THRONE), 0x1020000 without TRAINING when `FUN_140856bc0` is true (the faction has `+0x250`,
    or the squad runs an AI contract whose mission employer is of the player's faction). Slot 0 of the finder (`FUN_1408cebe0`) keeps pieces of the town the squad may use (`FUN_140621230`), not on the character's avoid set (`FUN_1405b0290`),
    that take one more user (`couldIOperate`, vfunc `0x500`), with no test of the distance to the character (only an `isFoliage` building, `+0xc0`, has to stand
    within 0.8 of the town's radius, `FUN_140926d50`); the first whose owner faction is the character's or the squad's and that no one else claimed (`FUN_1402690e0` < 1) is the target; none: 0.
    The list order is the zone map's (arbitrary).
  - Pieces: BF_CHAIR and BF_THRONE are sat on ("Chairs" below), BF_TRAINING (the dummy, function 7) is pretend-operated. 43's finder is the `Indoors` variant of the same class (vtable
    slot 5 `FUN_1408cbad0` lists the home's interior), so 43 takes training furniture and chairs but no throne (mask 0x2049a); 275's is the plain one, whose town scan also reaches furniture
    inside buildings (**Observed**: the bar-table finder, same scan, tests "inside the bar").
  - Meitou (`TownPlaceClaims.ClaimSitting`, on the package cadence): no piece claimed means the goal is not wanted; a squad does not sit where it stands. The town gate and the owner test above are
    applied as written, with the town the member stands in (radius test) and the building's owner = its property owner, else the level state's `owner faction ID`, else the town's faction;
    the player-side branch applies to an autonomous player squad's members, who also sit in the outpost they have as their town
    ([autonomous player squads](../simulation.md#autonomous-player-squads)). Pieces: a free chair, throne or (not for the player's side) training dummy in any building of that
    town (`TownBuilding.SeatAt`: the layout's chairs, then `Furniture`: layout thrones and dummies, and free-standing chairs, thrones and dummies), the nearest to the member (engine choice:
    the original takes the first of an arbitrary order). A dummy is stood at, facing its way, and pretend-operated like a home workstation (221 `Task_OperateMachine`: the functionality's
    clip, hunger rate and `animation events`; `AiSystem.PretendOperate`). Not modelled: the finder's usability and avoid-set filters (slot 0), a piece's own owner
    (the building's is used).
- **216 Ransacking town** (`AI::findRandomBuildingInTown` `FUN_1408cb510`, **Verified** by decompile): the squad's town (`FUN_140269cd0` flag 1: a war package's mission
  town is the campaign's target, a player outpost or a placed town alike), only when that hand does not resolve the town the character is in (vfunc `0x78`); a resolved town
  with no candidate gives 0, with no second town tried. Candidates: the town's vfunc `0x2c8` scan (as 275's, shared by `TownBase`, `Town`, `Nest` and `TownNull`) with
  `BuildingFinder_OnesWithInteriors`, mask 0x80000: the buildings of function key 19 BF_SHELL_WITH_INTERIOR (a building with an `interior` and no functionality of its own;
  walls are 20 and gates 21 even with an interior, machines their function; the mask's bits are the zone map's function keys, **Verified**, see
  [the zone map's building lists](buildings-production.md#classes-and-functions)) whose town it is (`FUN_1400f6c20`, nearest-town fallback included), then slot 5
  `FUN_1408ca540`: the root object's stored town handle equals the town's own (hand `!=`, `FUN_1400cd0b0`; so a building that takes the town only as the nearest is
  dropped), it has an interior object, and it is not a `WallBuilding`; no owner, public, complete or ruin test. Base data (**Verified**, scratch count over the base
  game's `TownBuildings`, 261 towns, 9766 buildings): 1299 of key 19; 1946 walls and 125 gates with an interior are keys 20 and 21; no machine building has an
  interior. The zones scanned are those registered with the town: its own and those within one zone of it as they load (`FUN_14092d730`, `FUN_14092dbb0`). The pick
  is uniform (`FUN_1409fb020`); its position is the plan's target (156 walks in, then 216 runs inside). 216's list B holds 5 hasWeaponEquipped, so an unarmed
  raider (the Fishmen's) plans 6 first, which puts its fists in hand (state 5, **Verified** by decompile), and then ransacks. Meitou: `TownWatchFinders.RansackTarget`, an outpost's houses
  from the player's complete, standing buildings whose `BuildSite.Town` names it.
- Chairs (**Verified**, BUILDING_FUNCTIONALITY records of gamedata.base / rebirth.mod / the install's mods, dumped): BuildingFunction 17 BF_CHAIR
  `chair`, `chair-fixed`, `chair-fixed 180` (animation "sitting chair"; Stool, Old Stool, Bench, Sitting Box) and `sit on floor (no chair)`
  ("sitting idle"; Sitting Pillow, Sitting spot (invisible)); 24 BF_THRONE `throne chair` ("sitting chair"); all `max operators` 1, all `use range` 10.
  Meitou (shared seats, [modding](../modding.md#furniture-use)): when a code mod registers a seat record with `ModContext.SetFurnitureUse`, each
  sitter claims its own `NODE_USE` spot through `World.Furniture` up to `max operators` (respecting priority, `Private`, `FaceNode`, per-node clips,
  and any `IFurniturePolicy`), keeps it, and shares a clip clock. This covers the Use order, jobs, implicit sitting, `CanSit` / `SitOn`, and
  autonomous town sitting (`RelaxInTownPackage`, `StayInHome`, `SitAround`, and `SitOnThrone`, alongside `IIdleSeatFilter`): autonomous townspeople
  and explicit sitters share free nodes on the same registered bench, and on a full player-outpost bench any explicit sitter (an order, a job,
  implicit sitting, `SitOn`) displaces one yielding autonomous player-outpost sitter rather than taking the whole bench. Unregistered seats keep the original one-sitter rule; `TownPlaceClaims.Operated`
  checks up to `World.Furniture.SharedSeatReach` (0 when no seat is registered) for unregistered seats.
- Reaching a seat (**Verified**, `FUN_1405a2450`: a target that is not a point, hand type 0xb, goes to `AI::isWithinChoppingRange` `FUN_14059c6d0`):
  the seat is a building target, so the finished-path shortcut of a point target does not apply. The sitter arrives within the seat's reach
  (`use range` 10, 20 when stopped) of its position marker and on its floor, or within 15 in height inside a building
  ([Work distance](buildings-production.md#work-distance)); a path that ended elsewhere is "Task impossible", not a sit. Meitou (`AiSystem.AtSeat`, `InReach`):
  a chair or throne walk that ended on its own arrives only within that reach of the seat's origin (the walk's goal) and within `FloorSlack` 6 of
  the floor under it (engine choice: the floor test in place of the floor number); else it is a failed walk, and three give the seat up
  (`SeatUnreachable`). Before, a walk whose path ended on the floor above sat the walker down through the floor (#2024, **Observed** headless on
  the report's save: a Shek Golem moved 78 down onto an Admag Stationhouse chair in one tick).
- Sitting (**Observed**, decompile and disassembly of `Task_OperateMachine` slots 1 `FUN_14035b430` and 2 `FUN_14035bc90`): for a BF_CHAIR or BF_THRONE
  the sitter's body is put on the seat building's own position (vtable `+0x40`, its node origin, height included) with no offset, then turned to a look
  point. The look point starts as position + orientation × +Z (`UNIT_Z`):
  a seat faces its +Z. Slot 2 puts the mover's agent (`FUN_14065dc60`) and the body on the seat's position again each time it runs. Meitou (engine
  choice): a sitter the AI seated takes no root-motion step (`AnimationSystem.OnSeat`). sleepanim.mod (workshop 2810262017) gives `sitting chair` the clip `sitting_new` with
  `relocates` true and `loop` false (**Verified**, the merged record under that mod); moved by it, a sitter on an Admag Stationhouse bench went to
  the terrain 45 under the floor, the bench standing in the hole it cuts in the floor's mesh, and walked back up the ramp to sit again (#2024,
  **Observed** headless on the report's save under its load order).
- Seat beds (**Verified**, data probe of the install's mods): Universal Wasteland Expansion's `Bed (job)` is a BF_CHAIR (`sleeping (job)`, `flags` 0,
  clip `sleepinbed`) on the base Bed's mesh and two use nodes. Sat as above, its sitter is on the origin facing +Z, and `sleepinbed`'s `Bip01` side offset
  (-11.8 model X, [locks](locks.md#beds) "Lie spot") lays the body across the foot of the bed (**Observed** in Meitou on a player's save). Meitou's Fixes
  switch "Beds used as seats" (on by default, `World.SeatBedFix`, `SeatBeds`) lies the sitter of a seat whose clip a BF_BED or BF_SKELETON_BED functionality
  plays at its use node nearest it, facing the node's yaw - 90° as a bed's sleeper; a seat with no use node, or another clip (the base Bench has three
  nodes), keeps the origin.
- Seat facing (same source): a BF_CHAIR's functionality `flags` picks the look point. 0 (`chair-fixed`,
  `throne chair`) the seat's own facing; 1 (`chair`: Stool, Old Stool, Sitting Box; `sit on floor`) the nearest building of function 16 BF_TABLE,
  11 BF_CORPSE_DISPOSAL or 4 BF_REFINERY (the seat's parent building's furniture, else ones near the sitter); 2 (`chair-fixed 180`: Bench) keeps the seat's
  facing when that target is in front; behind it the original negates the absolute world-space look point, not the forward vector, so the sitter faces
  `-(seatPosition + forward) - seatPosition`, generally towards the world origin (**Verified**, `FUN_14035b430` branch `0x14035b936–0x14035b9b6`, Ogre's
  unary minus; **Observed** native 1.0.68 save: bench at XZ (-50595, -1005), yaw 0, table behind, seated yaw 1.5509452 rad). Meitou's Fixes switch
  "Bench facing" (on by default) turns it 180° instead; off gives the original's. With none found, the seat's facing. Layout stool rotations are arbitrary (Observed: the Hub's
  Storm House, up to 161° off their table).
- Seat XP (**Verified**, `FUN_14035bc90`): each update calls the operating XP `FUN_1408c7250` with the functionality's `stat used` for every function but 7 (BF_TRAINING),
  so a seat with a stat trains it while sat on, uncapped. No base-game seat sets one (dumped: gamedata.base, Newwworld, rebirth, Dialogue); mods do (CBT Gym Training Tools: thrones and chairs with strength 1, athletics 17,
  toughness 21, `output rate` 1). Meitou: `ProductionSystem.OperatingXp` for the player's seat jobs; NPC town sitters get none (not modelled).
- **24 Wandering** (`FUN_140998040`): the nearest town (squared XZ distance from the character, its own town included) of any type but a nest marker (type 8): the town list search
  `FUN_140927f10` is called with type filter 10 ("any"), which still skips type 8 unless the filter is 8 (**Verified**); list A holds `atATown`, so it is dropped while in a town.
  Meitou (`AiSystem.TargetFor`) skips `TownType.NestMarker`.
- **180 Man the gate** (`Task_ManTheGate` slot 2 `FUN_140342c50`, target `FUN_140338690`; **Observed**, disassembly): the gate is the
  task's target, else the Blackboard's home (`HOME_GATE`, cached on its first resolve from the platoon's home, `FUN_14026b410` **Verified**: it never follows a later change of the home; Meitou `Blackboard.GateHome`), else the town's gate nearest the character (town vfunc `0x308`), each only when it
  is a GatewayBuilding (vfunc `0x3d8`). The guard walks to its first door's point `+0x3bc` and turns along `+0x3bc - +0x3c8`. A door's
  two points (`FUN_14029cc90`) are its leaf's centre ± 15 (constant `0x14168a258`) along the leaf's thin axis, dropped to the ground
  ([door markers](pathfinding.md#gate-codes): the door box's `door navmesh axis` crossed with up gives the `+0x3bc` side);
  Meitou takes the fallback gate nearest the squad (one `Blackboard.Gate` per squad), not nearest each guard (engine choice, one guard per gate squad in practice).
  Meitou stands it 15 out on the `+0x3bc` side (`DoorSpot.Outward`) facing out (`AiSystem.FrontOf`, `GateGoals`); **Observed** (headless, a
  player report's save): at the Sho-Battai and Squin gates that side is the one away from the town's centre. Its list B needs the gate open (52), so the guard unlocks and opens it first
  ([locks](locks.md#doors) "Gate guards open their gate"). Gate BUILDING records have no nodes (**Verified**, the merged
  load order's Defensive Gates II-V), the door setup makes the gate's guard posts at run time (Gate posts above).

## Perma-jobs

A character's job list (the Orders menu's "Perma-Jobs"; class `OrdersReceiver`, base of `AITaskSytem`). Meitou: [simulation](../simulation.md#production).

- **Lists** (**Verified**, add function `FUN_1405086d0`, constructor `FUN_140507d20`): `OrdersReceiver` +0x40 is the order queue (a deque, count +0x60), +0x70 (count +0x78,
  data +0x80) a second list ([precedence](#precedence), source 3), +0x88 (count +0x90,
  data +0x98) the perma-jobs in priority order, +0x35 the jobs switch. Each entry is a Tasker: +0x10 target hand, +0x70 its TaskData (+0x44 task type).
- **Adding** (**Verified**, `FUN_1405086d0(orders, type, target, position, permanent)`; Shift with an order, tutorial `FUN_14098d8c0`):
  1. TaskData row +4 set and +0xc set: the type becomes +0xc (orders too).
  2. Not permanent, or the resulting row's +4 is 0: appended to the second list +0x70.
  3. Else refused when a job of that type exists and the row's +8 is 0, or when one exists with the same target. Otherwise appended, the jobs
     switch turns on (`FUN_140508210`, which also posts a UI event for a player character), and +0x10, when set, is appended as a second job on the
     same target with no checks (0x1f becomes 0x121 = 289 when the receiving character's vfunc +0x248, `asAnimal`, is non-null: **Verified**, `FUN_1405e1f50`
     returns the character itself in the `CharacterAnimal` vtable, `FUN_1405e5950` returns 0 in `CharacterHuman`'s; only this companion is converted, a Follow job 31 stays 31). Type 45 also stores
     the target at +0x18.
  4. The planner is re-run (vfunc +0x18).
  5. For 45 and 31 the order giver `FUN_1405c8da0` then runs the circle break `FUN_1405c8c10`, which removes the 31 / 45 jobs and the one-shot follow that would close a
     circle back to the ordered character (**Verified**; [Following](animals.md#following)).
- **Ordering** (**Observed**, order dispatcher `FUN_1407fa650`): with Shift held (`DAT_142133449`) an order goes to `FUN_1407f5a90`, which adds it
  as a job to each selected character, then posts the Wwise event `Permanent_Job`; without Shift it is a one-shot order. Orders 0x2d (45), 0x111 (273)
  and 0xdf (223) are always added as jobs, Shift or not (**Verified**: the dispatcher hands them to `FUN_1407f5a90` with a literal 1, which the disassembly
  passes through the order giver `FUN_1405c8da0` as the job add's permanent flag, with the keep flag 0, so the order queue and the second list are
  cleared first); Loot with Shift on a building adds 124 "Hauling to". The Medic and Rescue buttons dispatch 58 and 148 the same way:
  one-shot, or list entries with Shift. Meitou (`PlayerInterface.OrderOrJob`): with Shift, Attack Target and Attack Unprovoked add 16, First Aid
  and Splint Injuries, Loot and Follow their jobs (`PermaJobs.Rules`); Bodyguard always adds 45 (+ 31). The adder shows no animal test (**Observed**), so a mixed
  selection's animals would take Medic, Rescue or machine jobs they never work; Meitou (`PermaJobs.Give`) gives an animal only 16, 45 and 31 (the animal menu's orders).
- **Row fields** (**Verified**, `FUN_140319a60`; the 36 rows that set +4, all others keep the constructor's 0, `FUN_14061d350`, which also sets +0xc to the row's
  own type). +4 kind (2 = turret jobs), +8 several targets allowed, +0xc job type, +0x10 companion:

  | Ordered → job (+ companion) | +4 | +8 |
  |---|---|---|
  | 87 → 87, 221 → 221, 124 → 124, 97 → 97 | 1 | 1 |
  | 152 → 152 + 124 | 1 | 1 |
  | 2, 95 → 125; 25 → 58; 249 → 250; 60 → 57; 26 → 238; 4, 5, 61 → 16 | 1 | 0 |
  | 146 → 234 | 2 | 0 (234: 1) |
  | 45 → 45 + 31, or + 289 for an animal receiver (31, 289 rows: +8 1) | 1 | 1 |
  | 148 → 148 + 106; 223 → 223 + 224; 273 → 273 + 274 | 1 | 0 |
  | 136, 137 → 137 + 138 | 1 | 1 |
  | 98, 175, 261 → 153 (153 has no +4: the bed order stays one-shot) | 1 | 0 |
  | 58, 250, 57, 238, 16, 125, 106, 138, 187 (plain jobs) | 1 | 0 |

- **Choosing** (**Verified**, decision pass `FUN_140510ef0`, job scoring `FUN_14050e5b0`, pick `FUN_140510650`; [Precedence](#precedence)): order list → jobs of kind 2 while
  the AI flag at +0xbc is set (and 187) → priority-3 goals → all jobs → tiers 2, 1 → idle. Within a job pass each job considered gets the key N+8, N+7, ...
  (N = list length) in list order, kept when its desire is above 0. The pick takes the highest key above 0. **So the first job that can run wins,
  and a higher job takes over as soon as it can run** at the next chooser run, which every AI update makes (`FUN_140511130`). **Observed** (vanilla, #1652's save, the owner): Manual Stone Processor listed above Stone Mine, the miner leaves the mine for the empty processor once the mine holds one stone (the fill finder takes any producer output holding the item, the one the character operates included); the key does not depend on the current task, so the running job keeps no priority beyond its place
  (**Verified**, `FUN_14050e5b0`). A job is skipped when: it has no TaskData; the switch is off and its
  type is not 16, 31, 45, 57, 58 or 250 (`FUN_14050c1c0`, tested in both the urgent and the full pass, **Verified**: these run regardless, so the medic job ignores the switch and rescue does not); its
  row can run but neither acts nor has an effect (row +0x14 clear; `FUN_14060f940`; an unmet list-B state skips nothing here, the planner looks for its provider, and a job whose plan fails passes to the next); its list A holds (done; `FUN_14060f570`,
  `FUN_14050c8e0`); or desire × target finder is 0. Type 187 (Obedient Slave) has a slave-state branch of its own: in slave state 1 and not sneaking it
  is scored by its master's Slave list before the list-B and list-A skips, which it never meets (row 187 has no lists, no effect and no +0x14, so the
  list-B skip would drop it). Meitou: `ListTests.JobSkipped`. A skipped job shows no failure text (**Verified**, `FUN_14050e5b0`: unlike the order
  step it makes no vfunc 0x2d8 text call); Meitou's job queue marks a stuck job with its cause (`JobStuck`, [Command dock](../meitou-ui.md)). The list pass has no faction test and the switch is on from construction (`FUN_140507d20`), so an NPC works its
  jobs (57 for a robot, 187 for a slave, [order givers](#order-givers)) as a player character does (**Verified**, `FUN_14050e5b0`).
- **Range** (**Verified** by decompile of `FUN_1405a3370`, `FUN_140599f30`, `FUN_140597790`, `AI::AI` `FUN_1406236d0`; names KenshiLib 1ce4a16,
  **Observed**): a job's walk is planned through rows 1 Moving / 67 Running, whose list B needs 27 `isMovementAllowed`, so a job whose target fails
  it cannot be planned and is skipped (so is every walking job while the character gets up). One-shot orders walk through 29 Move order, which lacks
  27, so they reach any distance. State 38 `hasOneWorkingArm` (list B of 87, 97, 146, 234) has no providing row, so those jobs are skipped by a
  character with no working arm.
  `AI::isMovementAllowed`: false while the character's +0x278 byte is set (KenshiLib `isCurrentlyGettingUp`); a target object goes to `isTargetInRangeForOrders(RootObject*)`:
  true when the target's `getCurrentTownLocation` is the platoon's `Ownerships::_homeTown`, else
  the position test below, else true for a character of type 1 that is attacking (`CombatClass::isAttacking` in (0, 1)). Position test
  `isTargetInRangeForOrders(Vector3)` by `AI::ordersMovement` (+0x2bc, `AIManuverabilityOrders`; the constructor sets 2): zero vector → true;
  2 ROAM_FAR: the 3D distance² from the character itself < 4.246733e7 (≈ 6517; 12.5 × the medic nearness 3397386.5); 1 STAY_CLOSE (standing order
  NEAR, the centre set to the character's position then): from `centerOfMovement` (+0x2c0) < `meiDistance` (+8) + 200 + `meiDistanceTolerance` (+0xc). Other values: false. Standing order FAR sets ROAM_FAR (EDX = 2 in the disassembly) and clears the centre target.
- **Implicit jobs** (**Verified**, `FUN_14050e5b0` after the list, only for a character of the player's faction (faction `+0x250`), the switch on and not sneaking
  (`FUN_1405c9750`); no slave test: neither the tail, 242's finder `FUN_1405a59a0` nor row 98's desire `FUN_1405a0880` reads the slave state `FUN_1405c8aa0`): lowest keys for the squad AI options at `DAT_142134690` (the overview's AI tab), each kept when its task's desire is above 0:
  +0x117 "Ditch items" → 242 "Ditching resources" (only with an empty task queue +0x60; the entry is tested afresh on every pass, nothing carries over, so a running trip drops out as soon as the finder finds nothing or an order is queued; finder `FUN_1405a59a0`: the carried ITEMs (type 4) of `item
  function` 0 or 15, and food (3) but the first, via `FUN_140749490`, **Verified**; that 242 passes the collect flag **Observed**; the nearest building in range whose accept test (slot 0x4a0) takes one, skipping
  ones the squad already uses, **Observed**, a function 2 storage or a machine but never a function 13 store ([ditching](#ditching), **Verified**); Meitou: function 2 storages and machines in the fill mask whose input has room (`ProductionSystem.DitchStore` / `DitchesInto`, #3160)); then, unless one of three tests holds (`FUN_1402b2b90`
  on the character's +0x450: hold position +0x12b on and not sneaking, **Verified**; byte +0x348, carrying someone; `FUN_1407f4d20`, the player
  interface's "is selected" (its selection set `+0x208`, the character passed in rdx; **Verified** through its callers `FUN_1407f7f20`, `FUN_1407f8410`,
  `FUN_1407f4dd0`, `FUN_14048f320`; Meitou `ImplicitPick`: `Player.Selection`), +0x116 "Sleep when injured" → 257 "Getting out of
  bed once healed" above 153 "Go home and go to bed", and +0x118 "Sit when idle" → 275 "Sitting around" (its task is built with a float 0.5 where the others pass 1).
  Tooltips (**Verified**, `FUN_140005e11`): ditch puts excess carried materials into storage when idle; sleep goes to bed when injured and idle;
  sit takes chairs and benches at home. its target finder is the bed search (**Verified**, [locks](locks.md#beds)). Saved as CAMERA bools ([save](../formats/save.md)).
  **Priorities and the committed bed** (**Verified**, decompile): the factory's fourth argument, kept at Tasker `+8` and handed by the pick
  `FUN_140510650` to the goal setter as the running priority `+0x20c`, is 2 for 242 and 153, 3 for 257 and 1 for 275. Row 153 has the commit flag
  (TaskData `+0x20`, 2 + r x 8 h), so once the implicit 153 is the current goal the chooser `FUN_140510ef0` runs committed at priority 2 and returns
  before the job pass (its `1 < +0x20c` stop after the priority-3 goals): neither the job list nor 257 is asked until the commitment has passed or
  the plan ends (98 is done by state 72 at a rested level above 0.9), and a list job that turns runnable does not get the sleeper up. The commitment is not saved: the save keeps the job list and the order queue, not the current goal ([save](../formats/save.md#order-queue)), so after a load the chooser picks anew. The order
  step, the urgent job pass and the priority-3 goals come before the stop. 153 plans into 98, so it is wanted by
  [row 98 Sleeping's desire](#slave-work-shout-and-capture) (its player-faction branch). Meitou: `ProductionSystem.BedCommitment` / `BedCommitted`, `WantsBed`, `GetsUpHealed`.
  Row 275 commits as well (goal timer 0.2 + r x 0.8 h from the pick; with `+0x21` its task ends at its own timer, rolled when it sits, and the chooser
  picks anew). At priority 1 its committed stop comes after the full job pass and the priority-2 tier, so a sitter the implicit pass no longer
  offers its seat (selected, holding position, the switch or an option off, sneaking) stays seated until the goal timer passes, while a list job,
  a ditch trip or a priority-2 goal still takes it up. **Observed** (1.0.68,
  a player outpost with a seat in an outhouse): a squad member sitting on the implicit job since the load, selected through its portrait, kept
  the goal Sitting around and stayed seated for about 20 game minutes, about 0.7 h after it sat, then stood with the goal Aimless and stayed
  standing while selected; once another member was selected it sat on the same seat again. Meitou:
  `ProductionSystem.SitCommitment` / `SitCommitted`, `SitTimer`.
  The other options of the panel: [Squad AI options](#squad-ai-options). Feed and share: [eating](character-stats.md#eating).
- **Save** (**Verified**, `OrdersReceiver` vfunc 1 / 2; 4122 GAMESTATE_AI records of the owner's saves, 199 jobs, types 187 and 57 only): record
  `ai` (GAMESTATE_AI); bool `jobs` = the switch; per job i from 0, int `pjob<i>` (type) and handle `pjobT<i>`. The loader re-adds each job
  through the add function with the permanent flag (`FUN_140508e10`; so companions and the switch are re-run) until `pjob<i>` is missing, then reads
  `jobs`. So a list whose Staying close the player dragged away from its Bodyguard loads with 31 right after 45 again, the saved 31 refused as a
  same-target duplicate (**Verified**, decompile; **Observed** in the original 1.0.65 through the harness: a Meitou save listing 45, 57, 58, 250, 31
  loaded as 45, 31, 57, 58, 250, read from `OrdersReceiver` +0x88). Meitou (engine rule, #2166): `PermaJobSave.Read` puts each saved job back
  without its companion (`PermaJobs.Restore`), so the list loads in its saved order. `AITaskSytem` vfunc 1 / 2
  also saves the order queue (+0x40 deque, [format](../formats/save.md#order-queue)). The GAMESTATE_CHARACTER bool `chase mode` is the
  same switch (**Verified**: the writer `FUN_1406280a0` stores the byte +0x35 of the orders receiver at character +0x650 → +0x20; the loader
  `FUN_140626f50` passes it back as toggle 15); the orders panel's `OrdersChaseButton` (captioned JOBS) is this switch.
- **Finders of the jobs** (**Verified** registrations in `FUN_140319a60`, finder thunks resolved; readings **Observed**; "sensed" = the
  character's sensed list `FUN_140853960(include, exclude)`):
  - 58 Medic / 57 Robotics: `FUN_14099f690` with a flag (58: 0, 57: 1; [Medic jobs](#medic-jobs)). Desire `FUN_140998410` (both, and 250). The Medic button gives 57 with 58 for a
    squad with a robot ([ui-input](ui-input.md#6-event-dispatch)).
  - 250 Splint Rigging: `FUN_14099e240` ([Medic jobs](#medic-jobs)).
  - 16 Attacking enemies: `FUN_14059f3a0` ([Combat goals](#combat-goals)); it searches only while the AI's +0xbc (`numEnemies`,
    [senses](perception.md#senses)) is nonzero, which is also the condition of the kind-2 job pass above.
  - 238 Foraging animals: `FUN_1408ce3a0`: the first sensed (0x18, 1) character that is down (`FUN_1407d1440`: carried, or ragdoll flags), an animal
    (vfunc 0x248), not carried, is regarded by the forager as an enemy (its slot 125 with the disguise flag clear) or has faction flag +0x1d0 (not real; Meitou
    `CarrySystem.Forageable`), is in no give-up list, and holds an
    item that has a store (`FUN_140998950`, inventory then backpack, over `FUN_14059acd0`, **Verified** decompile): a complete building with a production interface of
    the forager's faction (a player-side forager: any player-faction building) within the AI's range mode (ROAM_FAR: squared 4.2467e7) whose `canHaveSomeOfThese` takes
    it, the nearest. Effect 148 → row 241, a timed take of one item kind ([foraging take](carry-loot.md#34-foraging-take-row-241)). Meitou `CarrySystem.Storable`: storages only, `MachineData.Accepts` for the slot test (free room not tested). The finder skips a body on the path-failure list (`PursuitSystem.PathImpossible`; **Verified**); only pursuits write that list, the loot walk writes none.
  - 244 Grabbing food, update `FUN_140340850` (**Verified**): the candidates are the building's food list, else its inventory items of function 15 first, then 3; function 3 is always accepted, function 15 for an animal or when the race's `special food` lists it (`FUN_14042ee50`); the first accepted goes into the worn backpack when it takes it, else into the character's inventory, one item, then the task completes (fails with none). One take per meal (**Observed** in the original 1.0.68, 2026-11-19, three hungry player characters in one save: one item each, into the worn bag when it had room, else the grid; one bite, the rest kept on the character, no further food run for an hour or more). Meitou: `TownDutySystem.GrabFood`; food in the worn bag counts as carried (`FeedSystem.CarriesFood`), so the item taken stops a second run before the bite, which comes at once ([eating](character-stats.md#eating)). With Fixes "Eat from a food store with a full bag" a take that moves nothing because the bag is full bites from the store instead (`FeedSystem.EatFromStore`).
  - 223 Remove Home Intruder: `FUN_14099c110`: the first sensed (0x400e, 0x201) character, not carried, inside a building whose handle equals the home building hand of the character's
    Ownerships (+0x38; `Hand` vfunc 0x10 is "not equal", so the test `== 0` means equal), down (vfunc 0x30), special state
    (+0x2f8) 0, i.e. not in a bed or cage. Vfunc 0x30 is `FUN_1405c9e10` (**Verified**): true for dead, unconscious, ragdolled, carried or crippled (leg state >= 3), and the finder has no race test, so a non-carriable one is returned and then refused by the lift. It walks the sense map alone, in map order, with no distance cut and no sight test of its own, so a body sensed once stays a candidate while its entry lasts (120 sense units, about 2.2 game hours, for a player character in the member's home: [decay](perception.md#senses)). **Observed** in the original (Kenshi harness, #2857's save replayed three times: the Spider Factory Foreman beside a knocked-out player character inside his home, the Ancient Factory): he walks off under 38 Static guard, away from the body, and starts 223 where he stands, 0.41 to 0.46 game hours after load, 520 to 680 from the body; the scores then were 38 0.5 and 223 0.625 (current). A new 223 scores 0.5 ([lifts](../simulation.md#town-duties)), below a committed current 38 (x1.25, [commitment](#desire-and-commitment) 0.1 + r x 0.5 h), so the start follows 38's commitment, not a sighting. A dead body is not returned: the include mask 0x400e needs tag bit 1, 2, 3 or 14 and a dead entry carries bit 4 alone (`FUN_1408580d0` sets it and returns; [sense tags](perception.md#sense-tags-who-is-an-enemy); **Verified** by decompile). Neither finder (223, 273) reads its input hand (`FUN_14060f1d0` passes the job's target; the finders leave that parameter unused), so the body clicked in the menu is not the job's: the finder picks the body. Meitou: the player's job takes `Medical.Incapacitated` (dead included), no `Carriable` test; the NPC duty (`TownDutySystem.HomeIntruder`, [Town duties](../simulation.md#town-duties)) only knocked-out, carriable characters, the nearest within sight range, the home tested by `SightMap.BuildingOf` (none on a roof) rather than the location. Data: 223 / 224 (with 283) are in every role of `Shop`, `Shop-24hr` (every bar's squad), `Civilian` and `Guard building, residents` (**Verified**, merged data probe). 273 Remove Intruder: `FUN_14099c250` (**Verified** by decompile; slot names KenshiLib 1ce4a16, **Observed**): only while the character's current town
    (vfunc 0x78 `getCurrentTownLocation`) passes town vfunc 0x2f0 (`Town`: +0x3b0 set; `TownBase`: false) and `FUN_1406211e0` (`Ownerships::isMyTown`: the town is
    `_homeTown` +0x30, `occupiedTown` +0x80, or of the Ownerships' faction +0x70); sensed (0x400e, 0x201) in the same town, not carried, unconscious (vfunc 0x30), special state not 2 (not
    caged), `amInsideTownWalls` (vfunc 0x118) > 0 (inside a building: that building's value, a gate by the side it stands; outdoors the gate code the [gate-code pass](pathfinding.md#gate-codes) gives it). A knocked-out patient in a bed passes, so guards throw it out of a rented bed (issue 751); Meitou `TownDutySystem.Intruder` skips bodies in a bed. So Throw out of town on a corpse adds 273 and 274 and nothing is carried (**Verified** by decompile, the mask above; Meitou the same, `ProductionSystem.FindTownIntruder`, #1943).
    So an occupier removes intruders from the town it holds. 273's desire is AI slot 60 `FUN_140597f20` (**Verified** by decompile): the lift desire of slot 59 (below), and when that is above 0 and the character has a current town, 0 when the town is no Town (vfunc 0x268 null), has no gates (0x2f0, +0x3b0), or its walls are locked up (0x300, Town slot 96 `FUN_140929820`) and the character's faction is the player's (faction +0x250); Meitou `TownDutySystem.TownLets`. Meitou for a player character (`ProductionSystem.FindTownIntruder`): the carrier's current town (its [status town](carry-loot.md#the-status-town), so one that dropped a body past the edge stays in it within 1.5 x the radius; issue 1563) is a town of the player's
    and the body's current town is the same, the body inside its walls (`TownDutySystem.AmInsideTownWalls`), a building not needed, and the desire's town test (`TownDutySystem.TownLets`: gates, not all shut; #3457). Their companions 224 / 274 carry the body outside: `Task_TakeIntruderOutside` (**Verified** by decompile, slots 2/5/7 `FUN_1403355e0`/`FUN_14033da80`/`FUN_1403356e0`) walks
    to the point beyond the home building's first door (`Building` vfunc 0x3e0 `FUN_1400f7080` → the first entry of the door list; `FUN_140296a40`: A + (A - B) x 1.1, **Verified**, the same point as Leave Building's; Meitou `ProductionSystem.OutsideGoal` via `AiSystem.DoorExit`, the lowest door index, and `TownDutySystem.HomeDoor` for the NPC goal; no door: the town's exit point, **Verified** `FUN_140335480`: with no first door it calls the building's town's vfunc 0x38 with the carrier's position); its update (slot 2) ends the task
    without a home building; while the carrier stands in a building (Character vfunc 0x1d8 `FUN_1405ce020`, a handle of a type other than 0xb) it sends the move and calls slot 5, outside one it only calls slot 7 (shared with 274), which does nothing while the movement controller's moving byte (+0x24) is set (it zeroes the timer); when clear it stamps the clock once, and drops the body (`FUN_1405ce1e0`) when the movement says the walk is over or elapsed clock hours x 60 >= 5 (**Verified**; so the 5 minutes count only time standing still). Meitou `ProductionSystem.CarryOutOver`: GoTo task = moving; the walk the job started having ended = walk over, a failed one (no way there) a lost walk that keeps the body (`FUN_14050d970`; #3457); the drop is `CarrySystem.LetGo` (the unlink, no put-down knock-out), for the NPC duty too (`TownDutySystem.LetGo`). 274's list B holds 90 DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS (224's does not), whose providers a player-side character does not plan with, so a player carrier whose way out is shut by a gate that is not open keeps the body (Meitou `ProductionSystem.CarryOutShut`; **Observed** in the #1690 save: the carrier stands in a walled part whose only gate is closed, gate route state 3 to the outside, with the town's other gates open). `Task_TakeIntruderOutsideTown` overrides only slot 2 (`FUN_140335830`, **Verified**: its vtable by RTTI name; slots 5 / 6 / 7 are 224's): with no home test, on every call it asks slot 6 for the point with no building, writes the mover's mode 2 for any faction ([force speed](pathfinding.md#force-speed)), sends the move, then calls slot 5 and slot 7. So it runs to the town's exit point (`Town` vfunc 0x38 `FUN_140927120`, [the town waypoint](factions-squads-towns.md#off-screen-world)) and drops it there.
  - Lift and delivery are separate (**Verified**: row 138 has list A 99 and no desire, its finder never calls the disposal finder, `FUN_14050e5b0` keeps a job while desire x finder > 0; row 137 has list B 99): a dead body is lifted with or without a machine or the delivery job 137, and 223 / 273 lift without 224 / 274 in the list; only the delivery jobs need their building / companion, else the carrier keeps the body. Meitou: 138 and 137 are two jobs (`ErrandJobs.CorpseCanRun`: 137 needs a disposal, `NearestIncinerator`), and `ProductionSystem.DeliveryReady` holds an intruder's carrying out while its companion is missing (the Corpse Disposal order needs no job). A carrier still holding a body it does not regard as friendly, its carrying out broken off (a fight, an order), starts it again from where it stands, as 224 / 274's desire (2.0 whenever such a body is carried) gives (`ErrandJobs.CarriedOut`; issue 1480); 274 not for a body in no town, whose list A 164 then holds, so a body lifted in the wild stays on the shoulder (Meitou: in no town of the player's, the towns its carrying out knows; issue 2001).
    A dead body the player's Put Down (69) sets down is lifted again at once by the carrier's own 138 / 137 and delivered: nothing marks the body or
    holds the jobs, so only the Jobs switch off or the jobs removed keep it down (**Verified** in 1.0.65 with the Kenshi harness, a carrier with
    Corpse disposal and Find corpses: `kh track` shows 69 Putting down, then 138's lift of the same body and 137 into the furnace; by decompile,
    `FUN_1408ce170` reads no ignore map and the put-down end `FUN_1403509f0` and unlink `FUN_1405ce1e0` write none). Meitou the same (#1718).
    With Throwing out (274) also in the list and 137 not taking the body, the carrier loops: 138 lifts, 274 walks and drops, 138 lifts the same
    body again (**Observed** in 1.0.65 with the Kenshi harness, the #2523 feedback save, a player outpost with a corpse furnace after a raid:
    `kh track` of a worker with the three jobs shows 37 rounds of 138, 274, no goal in four game hours on one body). Meitou the same (#2523).
  - Claims (**Verified**, `FUN_1408d0770`, `FUN_1408cfb00`, `FUN_1408ce170`): `FUN_1402690e0` counts the entries of the squad blackboard's goal list (+0x238) whose worker is another character and whose target is the given hand; a count >= 1 skips a candidate machine, cage building or body. The scope is the squad: other squads may target the same body. Carried bodies are skipped globally (the carried byte). Meitou: `SquadGoals` (one list, systems publish their pairs through `IGoalSource`; `Working` = FUN_1402690e0, `IsMine` = FUN_140269190); the carried byte stays a global set (`Lifted`); the machine claim is the errand's `Site`. Callers on it: corpse/intruder errands, captive gathering (217's cage and occupant; 173's finder allows 0x100, i.e. no claim), NPC looting (FUN_14099ae10 counts the squad's entries, **Verified**), the medic and splint finders (FUN_14099f690, FUN_14099e240). A squadless character (test worlds only) shares one list. Entries (the `+0x220` map) are keyed by worker, one each, with no timer: the goal setter (`FUN_14050caf0` → `FUN_140269e90`) writes the goal's type and target and blanks the sub-target, a plan task's start (`FUN_14050d540`, the body's `FUN_1405c6d20` / `FUN_1405c6ec0` → `FUN_140269f70`) writes that task's target as the sub-target, and `FUN_140269f30` blanks the entry (the ragdoll wipe), so a claim lasts until the worker's next goal (**Verified**). The 3 s timer (`0x40400000`) belongs to the requests map `+0x158` (`FUN_140269ff0`, aged and removed by `Platoon::update` `FUN_14026a320`), not to the claims. Meitou (engine): `GoalClaims` (`World.Claims`) keeps each (worker, target) pair for 3 s after the sources last published it, refreshed once a tick, one per pair (its cage-and-captive duty adds two).
  - A machine whose path failed (**Verified**): `FUN_1408d0770` skips a building in the AI's ignore map (`FUN_1405b0290`); `FUN_140796ed0` (path-impossible notice, e.g. 'Task impossible: X can't get to Y') stores 20.0 for the hand and tells the squad blackboard, re-armed while the path stays impossible. Meitou `ProductionSystem.NoteWalkEnd`: a walk to the machine that ends short of it skips that machine for 20 s for that carrier, in the same ignore map as the builders' (`CharacterCold.Ignored`, not saved; the combat chase, first aid and the finders of patients, builders and carriers all read it); no walk limit and no body give-up any more (the carrier waits holding the body when no machine remains).
  - 138 Find corpses: `FUN_1408cfb00`: a building of function 8 (cage) of the character's (`FUN_1408cbea0` mask 0x100) holding a dead,
    non-robot body (the robot byte is tested only in this cage stage and for an animal finder, **Verified**; a human carrier lifts a dead robot lying outside) not claimed by a squad mate, else `FUN_1408ce170` (the nearest dead uncarried body by 3D distance: sensed (0x10, 0), down `FUN_1407d1440`, not carried, a flag at +0x5bc, not claimed; for
    an animal finder only other races). Neither stage reads `pathFailures` or tests the way (**Verified**, decompile: the claim count `FUN_1402690e0` only). Meitou's lift then takes that cage corpse out (`CarrySystem.BeginPickUp`, `TownDutySystem.StartLift`); refusing an imprisoned body left the finder stuck on the cage or peeler corpse and the ground corpses unhauled. The lift's plan `[67, 68, 138]` walks by 67 Running, whose list B needs 90 `DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS`; its providers 122 and 270 are restricted rows ([planner](#planner)), so for a player's character a body behind a gate that is not open fails the plan and the next job is tried (the rows and the restriction **Verified**, row table and `FUN_14051bae0`; the failed plan is an inference from them, **Observed** by the reporter of #1640: vanilla ignores such bodies until the gate opens). Meitou: `ProductionSystem` `GateShut`; a lift under way stops when its gate shuts (`ErrandJobs.Stop`). 137's delivery plan `[1, 136, 137]` walks by 1 Moving, whose list B needs 90 too (row table, **Verified**), and the disposal finder does not test the gates, only skipping the ignore map's path-failed machines (`FUN_1408d0770`, **Verified**, decompile: no gate-code or route-state call in its call tree), so for a player's character carrying to a disposal behind a gate that is not open the same plan failure applies (the same inference, **Observed**). Meitou: 137 does not run then, and a delivery under way ends when its gate shuts, the carrier keeping the body (`ErrandJobs.Deliverable` / `CorpseUnderWay` / `Stop`, `ProductionSystem.ShutOut`; the gate tested at the walk's goal, `DisposalShut`); the Corpse Disposal order is not a job and is not held back. With nothing carried, 137's plan follows only the providers of its first unmet list B entry, 99 (`FUN_14051b630`, **Verified**), so it is the lift's and never asks row 1's 90: the body is lifted whatever the disposal's gate, then held while that gate stays shut (Meitou the same). 137 Corpse disposal: `FUN_1408d1090` → `FUN_1408d0770`(1, 0xb): the building of function 11 (BF_CORPSE_DISPOSAL, the Cooking pot / Corpse disposal
    functionalities of `Four Cadavres` and the rebirth shredder, **Verified** data) among the character's buildings whose `UseableStuff` vfunc 0x4f0 holds, weight clamp(1 - d^2 / 2.1233664e7, 1e-5, 1) (`FUN_1409b2380`, d = 3D distance to the character, 4608^2, **Verified** `DAT_14172e248`; the first listed wins ties, so everything beyond 4608 goes to the first listed). Candidates (**Verified**, `FUN_1408cbea0` / `FUN_140a00690`): buildings within 1.1 x `Town::getRadius` of the character's current town (location +0x88), else of the nearest town if within squared 1.5625e7 (`DAT_14172dd88`), else of every town; plus the squad's home town. Meitou `CorpseDisposal.Find` for the player's job and the NPCs alike (player machines, placed town buildings and interior disposals, `TownBuilding.Disposals`; the gatherer as `FixtureRegistry.TownCandidates`),
    x100 for the character's faction (else it must pass `canIUseThisBuilding`, `FUN_140621230`, [locks](locks.md#beds): every function-mask finder applies it, not only the ally test) (`FUN_140621230` **Verified**, standalone building: the character's faction, or the building's faction is not hostile to it (relation <= -30, `FUN_1406b26d0`) and is its ally (same faction, allied flag or relation >= 50, `FUN_1406b2630`); nested buildings have extra branches, not traced. Meitou `FixtureRegistry.CanUse`, the same test the cage finder uses: own faction, not hostile and ally by relation, occupation town, squad town, public building; weighted x1 against x100 for the player's own), x100 when its owning object is the squad's home building (Ownerships `+0x38`), x1e-5 for a law enforcer (`FUN_140599600`, not a "player-type squad member") when the parent building exists and its vfunc 0x290 (`isPublic`, building `+0xc8`) is false (**Verified**, `FUN_1408d0770`);
    the heaviest wins. At the machine `Task_FeedCorpseIntoMachine` (136; slot 3 `FUN_1403567a0`, **Verified**) lets go of the body and kills/removes it ("incinerated or cooked"), plays `Armor_Worn` and
    `Character_Drop_Person` and floats the functionality's `string` over the machine ([corpse machine label](buildings-production.md#classes-and-functions)).
  - 45 Bodyguard, 31 Staying close and 97 Training have no finder: they act on the job's own target; 45 and 31 are goals (Task_Blank, rows above) on the job's character, the context menu gives
    them as "Follow" (31) and "Bodyguard" (45), the dispatcher always adds 45 as a job. None of 31, 45, 289 has 47 `IS_CARRYING_SOMETHING` in list B (row table), so nothing in
    those rows stops a carrier following. Meitou: a carrier standing idle with nothing under way (after a pick-up order, a 148 lift or a finished move order, whose provenance stays; #711) takes them up, ahead of 106 when listed above it; one
    whose job, errand or order still holds the body does not, and the other production list jobs wait until the body is put down (`ProductionSystem.AbleFor`). 97 is `Task_UseTrainingDummy` (slots 1-3 `FUN_1403513a0`, `FUN_14035c1e0`, `FUN_140345570`; **Verified** by
    decompile): the dummy (function 7, BF_TRAINING; the animation event `Impact Dummy`, a "Training" progress bar for the player's characters) is operated through `UseableStuff` vfunc 0x4b0: with a
    positive `stat used` (+0x3f8) it calls the continuous XP entry with a cap, `FUN_1408c64f0`(stats, dt, 2.0, &stat, cap = the float +0x1a4, stat number): nothing once the stat is at the cap, else the
    same gain as the operating XP (`0.02 x dt x exp gain mult x 2.0 x race[stat]`) through the core curve with that cap, ((cap - stat) / cap)^2, so the stat approaches the cap without reaching it.
    The cap is **Observed** to be the BUILDING's `output rate` (MkI 6, II 11, III 16; lock 11/21/31; assassin 10/20/30; the descriptions promise levels 5/10/15, the displayed level being the whole part);
    the field +0x1a4 itself was not traced to the record. The bar shows the stat's fraction (+0x3a4). Meitou reads it as the stat's fractional part (`TrainBar`; **Observed**). The row's conditions are 38 `hasOneWorkingArm`, 73, `isAtLocation`.
    The XP is the user's own stat, not the injured one; it trains no weapon skill. Weapon in hand (**Verified**, the start `FUN_1403513a0`): at a dummy whose `stat used` is 2
    (Melee Attack: Training Dummy MkI-III, whose `animation` is `chop down static`) the first item of `back`, else of `hip`, that AI slot 0x68 `FUN_1409991d0` passes (a
    WEAPON or CROSSBOW the arms can wield, [arms](combat.md#arms)) goes to Character vfunc 0x3d8, so a crossbow first in `back` is drawn too; with none the hand stays as it
    was. Slot 0x68 passes a crossbow: the Crossbow class (constructor `FUN_140898c90`) keeps Weapon's vfunc 0x2e8 (returns itself) and sets category 6, which needs both
    arms, and an item in a section of kind 0 (`+0xb8`: `hip` and `back` are 0, `main` 7, `backpack_attach` 12; `FUN_14062c4e0`, `FUN_14062a130`) passes outright.
    The update (slot 2) plays the BUILDING's `animation` clip whatever is in hand, so a back crossbow is swung at the dummy (**Verified**, disassembly of 1.0.68,
    and in the original through the harness: a fresh character with an Oldworld Bow MkI in `back` and a Ninja Blade in `hip`, Training at a Training
    Dummy MkI, chops with the crossbow, the blade sheathed). At any other dummy (locks, assassination, thief boxes, the Training Turrets of function 7)
    vfunc 0x2d0 puts the weapon away. The end (slot 3) sheathes nothing.
    Meitou: `ProductionSystem.HoldForTraining` every update at the dummy (a back one-arm weapon with the left arm out gives the hip one, as `Fighter.Weapon`; engine
    choice), and the player's sheathing at work (`CombatSystem` Act) leaves a 97 user alone. [simulation](../simulation.md#job-lists).
- **UI** (strings, `FUN_14072b540` JobsPanel): "No jobs assigned", "To add jobs, hold shift key when giving an order", the Jobs toggle "If this is
  disabled then the character won't do any of the jobs listed."; tutorial: jobs are reordered by dragging and removed with X.
  Row text: [Jobs list](ui-screens.md#4-hud-mainbargui).
- **Unknown:** what list A/B mean per job type in detail (operating 87: A `IS_WORKING`; B free slot, power, inputs not
  empty, output not full, at the machine). 124 "Hauling to" needs 67 `haveSomeResourcesFor`, which row 94's list A achieves
  ([sources of 124](buildings-production.md#hauling)).

### Medic jobs

**Verified** (decompile of `FUN_14099f690` (Medic 58 passes 0, Robotics 57 passes 1, and the NPC `Medic` goal), `FUN_140998200` (need), `FUN_140998b90` (nearness), `FUN_140998410` (desire),
`FUN_14099e240` (splint finder), `FUN_140646400`; constants read from the exe). Names from KenshiLib 1ce4a16: `Blackboard::howManyGuysWorkingOnThisSubTarget` (`FUN_1402690e0`), `isMySubTarget` (`FUN_140269190`),
`isTargetMarkedForDeath` (`FUN_14032eb40`), `AITaskSytem.pathFailures` (+0x218, the "give-up list"), `Character::isAlly` / `isEnemy` (vfuncs `0x3f0` / `0x3e8`), `amInsideTownWalls` (`0x118`), `isIndoors` (`0x1d8`, a building
hand), `isGettingEaten` (+0x279), `CharStats._holdPositionMode` (+0x12b).
- **Stand still** (**Verified**, `FUN_1403563a0`, vtables of `Task_FirstAid`, `Task_FirstAidRig` and `Task_MakeTargetStandStill`, whose slot +0x28 is the same `FUN_1403346d0`): rows 25, 249 and 60 need 42 `targetStandingStill`, which row 64 Stand still dammit! provides; every update of 64 (its slot 1 is empty and its slot 2 calls slot 5) and of First aid asks the patient for 62 Standing still at tier 3 for 3 s ([requests](ai.md#requests)); the splint update `FUN_14034ef20` posts the same request itself, on the medic's own platoon's Blackboard (`FUN_140507070`: AI `+0x10`, the platoon, `+0xf8`), and faces the patient. A medic treating itself stops its own movement instead (vfunc 0x98 of `+0x640`, **Observed**); a target with byte `+0x3d4` set is replaced by a handle at `+0x380` first. The work clip is played by the treatment's update (`FUN_14051eab0`), which runs only once 42 holds, so a medic kneels only at a patient standing still (**Observed**). The request is a tier-3 candidate (`FUN_140510d60` / `FUN_140510ef0`, [precedence](#precedence)): an order, a committed goal above 2, the urgent job pass and any priority-3 goal that scores more than 1.4 (1.75 while current) outrank it; it outranks every job and the lower tiers; 62's list B `!39` fails it under a threat within 40. Meitou (`FirstAidSystem.AskToStandStill`): a medic files it every tick on its patient's squad while out of reach of a patient that fails 42 (`TargetStandingStill`: row 25 lists 42 before `isAtLocation`, so 64 is planned before the walk and a walking patient is stopped, not followed: a medic that stands stays standing while it asks, and only a walk already under way goes on, as 67 re-aims at its target; medics that set out after an obedient slave, their squad's leader among them, kept him walking to his place by that leader for hours, #3646), and in reach always (`Ai.BoardRequests`, [requests](ai.md#requests)), for the carrier of a carried patient; a splinting medic, once its patient keeps still (the splint's own update; row 64 before it asks as first aid does), files it on its own squad for the patient, no carrier swap, so a patient of another squad is not asked then; the patient's chooser weighs it and stands (in a bed it lies on: 62 needs no getting up), so a patient under attack whose 32 scores higher fights instead; the medic kneels (`CharacterCold.TreatKneels`) only in reach of a patient keeping still.
  State 42 `targetStandingStill` (`FUN_14079b120`, **Verified**): false only when the target's mover speed (`+0x640` object, `+0xb8`) is at least 1.0 and it is not ragdolled or carried (`FUN_1407d1440`: `+0x3d4`, or its animation object's WHOLE / CARRY flags), not in a bed or cage (`+0x2f8` = 0) and not getting up (`+0x278`); every other target counts as still (a crawler that moves is not). Lifts (rows 225 / 246, `Task_LiftSomething` start `FUN_14034f990` and update `FUN_140354ff0`, **Verified**) post no stand-still request and need no 42: the lifter only stops itself and plays `shoulder lift`, so Pick Up needs nothing from a walking ally beyond reach. Meitou holds a patient only for the treatments (first aid, splint, repair).
  First aid while crawling (**Verified**): rows 25, 58 and 269 are registered for the crippled repertoire (category 0x45 has 0x40, `TaskDataTable`), the update `FUN_1403563a0` tests no posture, and the clip picker `FUN_1405209d0` plays `medic`, or `crawl use` at posture 1 or 2 (staying low or crawling). A crawling medic treats; it is not made to stand first. Meitou: `Repertoire` / `CharacterFacts.GetUpGoal` already agree; a crawling NPC medic in the real save crawled to a patient and treated (**Observed**); a looping get-up report was not reproduced.
  First aid while playing dead: posture 3 is awake to the AI ([playing dead](ragdolls.md#playing-dead)) and row 25 has no `!26` (**Verified**); the Medic job treating its medic lying down is **Observed** (#870). Robotics and Splint Rigging treat theirs the same way: the desires of 60 and 249 (`FUN_14099df10`, `FUN_14099dc40`) only test the medical bytes `+0x161` and `+0x164`, both clear in posture 3 (**Verified**). A ragdolled or carried body walks no step (**Verified**, `FUN_1405d00b0` updates the `+0x640` mover only while `FUN_1407d1440` is false). Meitou (`FirstAidSystem.Awake`, `Itself`): a playing-dead medic treats only itself, lying, without the kneel (engine choice); a player order still gets it up first.
- **Reach**: the treatment rows' `isAtLocation` on the patient is `AI::isWithinChoppingRange`'s character branch ([buildings-production](buildings-production.md), **Verified** `FUN_14059c6d0`): the patient's radius + 7 x 3 (7 x 2 when it is ragdolled or carried), doubled once the medic stops. Meitou (`FirstAidSystem.ReachOf`): `CombatSteering.Radius` of the patient + 21 (14 for one down, playing dead or carried), doubled while the medic has no path, at least `FirstAidSettings.Reach` 14; a caged patient's cage spot keeps the flat reach (14, `StoppedReach` 28 once stopped). With the flat 14 alone a big animal's body held the medic just out of reach (**Observed**: a medic stopped 14.5 from a gorillo's centre and never treated it).
  A walk after a patient someone carries off is aimed ahead of it by the carrier's way in the 0.5 s between two path requests (engine choice, `PursuitSystem.PointAhead`): on paths to where the patient was, a medic running at 77 stayed 60 behind a carrier walking at 55
  (**Observed**). In the original medics catch such carriers (**Verified** live, 1.0.65: carriers at 55, their medics at 68 to 77, then treating them on the shoulder).
- **Give-up**: a task walk that cannot get to its target puts it in `pathFailures` for 20 s (`notifyPathImpossible` `FUN_140796ed0` stores 20.0; **Verified** callers besides the combat chase: the AI plan step `FUN_14050d970` when the task's reach test fails, and `AI::isWithinChoppingRange` `FUN_14059c6d0`, which logs "Task impossible: X can't get to Y"), so the finder skips that patient meanwhile. Meitou: the walk to a patient gives up when its path request finds none or one whose navmesh part ends farther than the treat reach from the goal (`FirstAidSystem.Schedule`); before, a medic re-asked the same hopeless path every 0.5 s (issue #124). A provisional route ends on the goal itself, so its last point said nothing: medics shut in a locked house stood at its corner nearest the patient, by its stair, for minutes (**Observed**, zone 39.16 at night). A medic at the end of a path asks for the next 0.5 s later, as a fighter does, not after
  the wanderer's 3 to 10 s wait (`MovementSystem.FinishPath`), so it keeps up with a patient carried off (issue #1572).
- **Kits**: any item of function 1 (organic) or 12 (robot) in the medic's inventory or its backpack (**Verified**: `FUN_14099f690` tests the inventory, then a second lookup of the backpack's inventory; `FUN_14004b84e` compares each item's function only, with no charge or quantity test). Squad mates' kits do not count for the job. The task then takes a kit from the medic's own main grid, then its worn backpack, the fewest charges above zero (the rig task's search, **Verified**; the first aid tasks share its vtable slot, **Observed**: [kit search](character-stats.md#first-aid-update)). The splint finder wants function 2 and takes X = min(the medic's `medic` stat, the kit's quality). Meitou: the Medic and Robotics finder (`FirstAidSystem.FindPatient`) tests the main grid and the worn backpack with `HoldsKit` (the planner's state 23), where the task takes its own kit from; a kit in a bag carried in the grid, not worn, counts for neither.
- **Arms**: the treatment rows 25 First aid, 60 Repairing and 249 Splinting have 38 `hasOneWorkingArm` in list B (**Verified**, `TaskDataTable`). Its evaluator `FUN_140998470` (**Verified**, decompile) is true for an animal (vfunc `0x248`), else only with the medical object's knocked-out (`+0x161`, set by the medical tick `FUN_140649320`) and dead (`+0x164`) bytes clear and one of its two arm bytes set ([arms](combat.md#arms)). No row provides 38 (**Verified**, registration `FUN_140319a60`: state 0x26 is only ever added to list B, `FUN_14060e940`; never to list A, `FUN_14060e710`, or as a goal effect, `FUN_14060e740`). The plan step re-tests a running row's list B (rows 25, 60, 249 lack `+0x16`, [precedence](#precedence)). So a medic with both arms out, a skeleton with both arms below 0 too, starts no treatment, of itself neither (**Verified**, the original 1.0.65 through the Kenshi harness: a skeleton with Medic and Robotics jobs and a Skeleton Repair Kit, both arms set to -20 in the save, stood "Standing still" after the Medic button with its arms unchanged; with both at 120 it went to "Robotics" and repaired its left arm to 195 within 25 s). A running one stops when both arms go out (**Observed**, from the plan step's re-test; not seen in the running game). Meitou (`FirstAidSystem.HasWorkingArm`): the First aid and Splint orders wait in the queue (`CanRun`, `StillHolds`), the Medic and Robotics finders (jobs, the Medic button, NPCs) and the splint finder find no patient, and a running job's or NPC's treatment ends (`ArmsOut`).
- **Weapon away** (**Verified**, registration `FUN_140319a60` and `FUN_14060e540`): list B of rows 25 First aid, 249 Splinting and 60 Repairing ends in 46 `isAtLocation` and !157 `hasWeaponEquipped` (a weapon of either kind in hand, the fists included), in that order, and only 7 Sheathing weapon gives !157; the planner follows the first unmet entry ([planner](#planner)), so a medic walks to its patient with its weapon out and sheathes there before it treats, as at a lock ([weapon away](locks.md#lockpicking-task_picklock-76-task_picklock_shackles-201)). The task's start and update (`FUN_14034ecf0`, `FUN_1403563a0`) put nothing away themselves. So no character, player or NPC, treats with a weapon in hand. Meitou (`FirstAidSystem.PutWeaponAway`, from `Schedule` once in reach): an order's, a job's and the NPC Medic goal's treatment start without a planned row 7, so the weapon is put away on reaching the patient, in the tick the treatment begins (#1946: an NPC medic fresh from a fight treated with its blade out).
- **Robotics repairs robotic parts, a person's limb too**: 57's goal is `!133` `needsFirstAid_robot`, 58's `!22`. Their evaluators (`FUN_14099da00`, `FUN_14099d8f0`, **Verified**) also ask for a robot race and for any other race, but a job's effect is followed whether or not it already holds ([planner](#planner)), so they do not gate the job; row 60's desire does (`FUN_14099df10`, **Verified**: the patient's robot need, with a repair kit held). The 57 finder also picks a patient with flesh wounds alone when the medic holds a first aid kit; the job does nothing for it. **Observed** in the original 1.0.65, a skeleton with only the Robotics job and both kinds of kit beside a Hive worker with a robotic arm: the arm damaged, it repaired the arm; the arm damaged and flesh wounds, it repaired the arm and dressed the wounds; flesh wounds alone, it stood by (and, before Operating machine, walked past a knocked-out human to its machine). With only the Medic job it repaired the arm as well (the patient a little short of blood too). Meitou (`FirstAidSystem.RoboticsPick`): job 57 starts only on a pick with a robot need for this medic (`TreatOrderDesire`), else it finds no patient (#1962, #4567); a running one is kept by the plain finder, as 58's (next bullet).
- **A running job is scored again** (**Verified**, `FUN_14050e5b0`, `FUN_14060fd80`): the job pass scores every job of the list on every AI update, the running one too, as desire x the finder's value, and only one above 0 is a candidate; rows 25 and 60 are never done (TaskData `+0x15`, read by the base slot 4 `FUN_14032dee0`), so their own list A `!22` / `!133` (need above 0.01) does not end them, and the finder takes a patient at any need above 0 (`FUN_14099f690` tests `0 < need`). So a medic walking to a patient that another medic has treated meanwhile (the finder finds no one: a need of 0 is skipped, the sticky pair needs a score above 0.001) leaves the job on the way; at the patient the treatment runs to its own end while the finder still finds it. Meitou (`MedicJobs.CanRun`, `Stop`; Medic, Robotics and Splint Rigging): the running job's finder runs at each decision; none found ends the treatment unless another job takes over (#1645). A running Robotics job is kept by the plain finder, not `RoboticsPick` (`TreatsOn`), so flesh wounds beside a robotic limb are dressed to the end and a repair runs to full (#2830). **Verified** in the original 1.0.65 through the Kenshi harness (#2830's save, Meitou-made): the skeleton's Scout Leg set to flesh 105 of M 145.72, its Robotics job repaired it (row 60, about 25 s) to exactly 145.72 and only then went idle. Engine choice: a finder that picks another patient switches to it only once the one treated needs nothing of this medic (`StillTreats`), so a pass 3 to 5 patient, which has no sticky pair, does not flip the medic between two.
- **Desire** (`FUN_140998410`): 0.01 while the AI's `+0xb0` is above 0, else 0.05 while `+0xbc` is above 0 (the senses' threat towards the medic and `numEnemies`, **Verified**, [senses](perception.md#senses)), else 0.1 while the medic carries someone, else 1. Always above 0, and `FUN_14050e5b0` keeps a job whose desire is above 0 (**Verified**). The finder has no squad-fight test (**Verified**, `FUN_14099f690`): the finder alone does not keep a player medic from a downed mate while its squad fights (**Observed**, offscreen sandbox run); the step does, through 15 Protect allies at step 4 ([precedence](#precedence)). Meitou: an NPC medic does not look while it carries someone (engine stand-in for the low desire; a kidnapper otherwise walked off after a patient with its captive).
- **Need** (`FUN_140998200`) of a patient for this medic: 0 while the patient's CombatClass `+0x130` is set (fighting). The kit test is on unless the medic is not of the player's faction and the patient is imprisoned or a chained
  slave of the medic's faction (`FUN_14032e2a0`, which then counts without kits); the organic need score ([first aid need](character-stats.md#first-aid-need-score)) counts with an organic kit, the robot one with a robot kit.
  Another faction's patient: x 0.8 when `isAlly` (relation 50 or more, the allied flag, squad memory), else x relation / 100, at least 0.05 (`DAT_141696c74`). The further floor of 0.01 for a player medic with a current
  task (`FUN_140507b70`: its task list is not just GET_UP 65 / 52) is dead code: it needs a factor at or below 0, which the 0.05 minimum rules out.
- **Nearness** (`FUN_140998b90`, flag = the medic's hold-position mode): 0 when the flag is set, the patient is over 40 units (1600 squared) from the medic and over 40 from its hold point `+0x130`; else 1 - d^2 / 3397386.5 (3D),
  at most 1 and at least 0.4 when both are in the same current town (vfunc `0x78`; Meitou tests the same building), else 0. Every pass hands it the medic's own flag (movement `+0x12b`, **Verified** disassembly of the four calls at
  `14099f974`, `14099fe77`, `1409a01d4`, `1409a039e`), so a medic on Hold walks to no patient, whatever the healing options allow.
- **Pass 1, allies** (sensed entries with bit 0 ally, none of bit 4 dead): not of a robot race (`+0x7c`) unless job 57; not being eaten (`+0x279` & 7); not on the AI's path-failure list; not carried by an enemy of the medic; not
  fighting (`isInCombatMode`); for a medic not of the player's faction the patient must not be maimed (`FUN_140644170`: a stump in a leg, or in both arms: limb states 1 at slots 2 / 3, or 0 and 1) and, when the medic is in a town (vfunc `0x78`; Meitou tests a
  building), must be seen or heard (the entry's two flags). Score = need x nearness. The same faction always counts; another faction only at 0.1 or more and (the medic is not of the player's faction, or **Heal Allies** `DAT_142134690+0x110`).
  The blackboard's sub-target list: when the score exceeds 0.001 and the pair (medic, patient) is on it, that patient is taken at once with score at least 0.95; a patient others work on (entries with another medic) x 0.05; x relation / 100 once more
  when not an ally (never for an ally entry). The highest wins; then **the medic itself** at its plain need beats it when larger; a robot-race medic on 58 does not count itself (**Observed**, original: a skeleton with only the Medic job and robot repair kits did not repair itself, and did once given Robotics). A found patient ends the search.
- **Pass 2, strangers** (sensed entries with any of neutral, knocked out, prisoner, crawling and none of enemy, dead): not of a robot race (job 58), not an animal (`0x248`), not being eaten, not of a not-real faction, not fighting. A free patient:
  not a bandit-class one when the medic's class differs, not an enemy, passing `FUN_14059a670` (**Verified** to be DC 55 I_SHOULD_HELP_THIS_GUY, Meitou `DialogueSystem.Helps`: same NPC class, not for a traitorous or bandit medic, yes when friendly, honourable both or loved, never when hated),
  seen or heard; it counts only when it is down (`0x30`) and the medic's **faction record says `heals strangers`**. An imprisoned patient (`+0x2f8` = 2): its cage must not be the blackboard's cage marked for death, the patient not a slave
  (status +0 = 1), and the cage owned by the medic's squad home (ownerships `+0x38`); a patient with no cage passes. A patient chained to this very medic (`FUN_14032e1e0`: chain flag `+0x320` and chain owner `+0x334` = the medic) passes iff its slave state is under 2, whatever the rules above gave, and any other needs them (**Verified**, `FUN_14099f690`:273-283; Meitou `FirstAidSystem.ChainedTo`: chained (`LockSystem.Chained`) and its owner, the leader of its master squad, is the medic). Then the medic and the patient must share the town
  (`amInsideTownWalls`) and the building (the location hands equal: Character vfunc `0x1d8`, slot 59, which stays the building for one standing on top of it, the on-top flag slot 60 is not read; **the earlier reading "different platoon" was wrong**: the hand's vfunc `0x10` is not-equal and the test needs false; Meitou `SightMap.LocationOf`; a caged patient's location is its cage's parent building, [place](perception.md#sight)). Score = need x nearness; the sticky pair of pass 1 applies here too (checked before the next rule); unlike pass 1 a patient
  others work on is skipped, not weighed. No 0.1 floor, no Heal Allies.
- **Pass 3, owned slaves**: the entries (hand types 1 character, 0x5b squad hand) of the medic squad's ownerships tree (the platoon's "slave list", character-ownerships `+0x10`; not a sensed-list or faction walk) that are chained (`+0x320`) slaves (state 1), known to the medic's own AI (`FUN_140855960` on the character's vfunc `0x68`, which returns `AI+0x28`, `FUN_1405c8700`: **Verified**, not the squad's), not fighting, not a robot (job 58): need x nearness. The pass asks no sub-target list (no `FUN_1402690e0` or `FUN_140269190` call in its loop, **Verified**), so every medic of the owning squad takes the same slave. The set is saved as the platoon's `slave<k>` list and is not rebuilt at load ([save](../formats/save.md#npc-platoons-meitou-mapping)). A slave whose Obedient Slave job plans a goal picks it at step 3, before the tier-3 stand-still request ([Obedient Slave](#slave-work-shout-and-capture)), so one walking to work walks on with its medics behind it, and they kneel once it stops (**Observed** in Meitou, #1661: a Rebirth sentinel squad of 18 followed its wounded slave to the quarry at night; 7 knelt there and finished the bandaging). Meitou (`FirstAidSystem.SquadSlaves`): the master squad is saved as that list and restored from it at a load, else from the `slaver` or job 187 handle; a slave with none counts for every squad of its owner faction, and one that a medic of any squad already treats is skipped (engine choice; without it a whole town guard treated one prisoner, #356). **Pass 4**, only while no one was found and the medic is in no town (its `getCurrentTownLocation`, vfunc `0x78`, is null: the status town `+0x88`, [status town](carry-loot.md#the-status-town); a building is not asked; **Verified**: the gate is `FUN_14099f690`'s `vfunc 0x78 == 0`, and the original 1.0.65 through the Kenshi harness, #2132: a player medic with Medic first in its job list and Remove Intruder / Throwing out after it, in a player base, picked up a knocked-out bandit with an unbandaged chest or stomach, and every time went on to Throwing out without treating it, while the same medic went at once to a squad mate whose chest was set to need aid):
  sensed carried (bit 15) patients, not a robot or animal, not eaten, seen or heard, whose carrier is of the medic's faction, any relation (an enemy's need x 0.05): need x nearness (flag = hold mode). Meitou (`FirstAidSystem.FindPatient`, `CharacterCold.StatusTown`) matches; a player medic
  without the Meitou-only Heal Carried ([squad AI options](#squad-ai-options)) skips those of a faction neither its own nor allied. **Pass 5**, after 3 and 4, when the medic's location (vfunc `0x1d8`, on top included) is its squad's home building (ownerships `+0x38`, hand vfunc `8`): the
  occupants of its cages (function 8 buildings of that place): need x 0.25 flat (`DAT_141696c80`), taken when above the best so far. So NPC guards patch up their prisoners, without a kit. Pass 5 does not ask how many others work on a prisoner, so a whole squad treats one caged prisoner at once (**Verified**: no `FUN_1402690e0` call in the pass; the original 1.0.65 through the Kenshi harness, a Holy Nation town's cell block holding a jailed player and caged bandits: all 7 members of the Paladin and Inquisitor squad there knelt in first aid, task 25, within 15 units of one cage at the same time, and 3 or more shared a cage for much of 7 game hours; #1335). Meitou matches.
- **Splint finder** (`FUN_14099e240`): no splint kit: nothing. Sensed allies, not robot races, not path-failed, not carried by an enemy, of the **medic's own faction only**; weight = `needsSplint`(X) (`FUN_140646400`, **Verified** by disassembly:
  0.1 when a part meets the [needsSplint test](character-stats.md#splints); -0.1 for a dead patient, else 0) x nearness (flag = hold mode) with the same sticky pair and x 0.05 rules; the medic itself at 0.1. No squad-fight test in the finder (**Verified**, `FUN_14099e240`), and the job's desire is `FUN_140998410` like the Medic and Robotics jobs (**Verified**: the registration `FUN_140319a60` gives 58, 250 and 57 the same desire thunk `LAB_1400442d8`, no other task uses it; that the thunk is `FUN_140998410` is **Observed**, the function is not in the decompile), always above 0, so a free player splint job runs while its squad fights. Meitou: the squad-fight wait applies to NPCs only (`FindSplint`; only the player's job calls it); the finder's `InCombat` gate on the medic itself stays.
- **NPCs run it as a goal**: the `Medic` AI_TASK (enum 58) is in the goal lists of most AI packages (Squad, Squad2 and Leader roles; e.g.
  `Guard building, residents`, `Guard town`, `Shop`, `Wandering from town to town`, the slaver packages; **Verified** by a data survey of the
  full load order, 2026-10-24). Its row in `FUN_140319a60` (like 57 and 250) has crowd factor `+0x34` 0.8 (**Observed**). Score = desire x weight x 0.8^n while the finder has a
  patient, else 0: the patient's need x nearness only picks whom to treat. n counts the squad mates on goal 58, whoever their patient is. **Verified** live in the original 1.0.65 through the
  Kenshi harness (its `plans` and `scores`; slave raiders walking home from a player outpost with its people on their shoulders, #4238): 1.000 for each raider with a patient and 0.100 for one
  carrying someone, while the highest need (medical `+0xac`) of anyone there was 0.328 and, later, 0.050; the current goal's key was 2.125 (weight 1.7 x 1.25), over 1.25 for 130, and the
  carriers' keys were 0.170 and, with one squad mate on 58, 0.136. So raiders with free hands bandage the captives on the way (22 of 25 carried people in 5 raids). In the guard packages it is **Urgent**, weight 1, above their NonUrgent posts (`Guard building, residents`, `Guard town`, the gate and slave-catching guards,
  bodyguards; **Verified** by a data survey of the base game, 2026-11-03), so a guard on its post leaves it to treat. `Shop` and `Shop-24hr` (shops and bars) list it Urgent, weight 1, hours 0-24, in all three roles; `hang out in a bar` NonUrgent; `Civilian` not at all (**Verified**, merged data probe, 2026-11-05). Meitou scores it (`AiBehaviour.Medic`): the finder runs in the serial
  `FirstAidSystem.SlowWorld` sweep on the NPC's turn and keeps its patient and score on the mind (`AiMind.MedicPatient`, `MedicScore`; it shares scratch lists, the think is parallel); the
  think weighs the goal at the desire from the medic's own senses while a patient is kept (`AiSystem.MedicDesire`: 0.01 / 0.05 / 0.1 / 1, crowd 0.8; `FindPatient` finds a carrying NPC none), planned as its own step, and the serial step after the think
  runs the finder again and starts row 58's Treat. Engine choice (the job's rule; how the original's chooser treats the same goal with a new target is not decoded): the goal's treatment ends, as a medic job's does, once its patient needs nothing of this medic (a fighting patient's need is 0) and the finder's kept pick is another or none (`FirstAidSystem.GoalPatientLost`; #1788: three sand ninjas walked to a squad mate in a crossbow fight with the player). An NPC whose lists hold no 58 treats nobody through the Medic goal (Fixing Legs below aside). A character without an AI mind treats nobody by itself: in the original a treatment starts only from goal 58 or 269, a medic job or an order, and no RACE or FACTION `AI Goals` list holds 58 (**Verified**, base data), so such a character has no list that could.
- **Fixing Legs** (269, `Task_FirstAid`; **Verified** by decompile: its registration in `FUN_140319a60`, desire `FUN_1409983b0`, the task's start `FUN_14034ecf0` and update `FUN_1403563a0`): a goal of 16 races' `AI Goals` ([ai](ai.md)), registered with no finder, no commitment and crowd 1. Desire 0 unless state 103 `myLegsAreMessedUp` holds; then 0.4 (`DAT_141696c90`) while AI `+0xb4` (SensoryData `+0x8c`, [senses](perception.md#senses): the threat towards others of its faction, not towards the looker itself) is above 0, else 1. A race goal has no target hand, and the task's start replaces a null target with the character's own hand, so the treatment is row 25's first aid on itself (skill x0.8, [first aid update](character-stats.md#first-aid-update)); neither the start nor the update tests the task type. So a crippled character on a full AI mind with a first aid kit (23), a working arm (38), out of deep water (139) and with no threat within 40 on itself (39) sheathes its weapon (157) and treats itself (a threat on itself has the providers 13, 35 and 234). The treatment does not stop when the leg holds again: it runs until the leg is fully bandaged (**Observed** in the original 1.0.68, 2026-11-18: a Hub Mercenary Captain of toughness 38.7 carrying two kits, left leg flesh set to -60 of 100 in a copied save, no other medic in reach, loaded twice: after waking he lay for about 2 game minutes with the goal text "Fixing Legs"; from then the goal text read "Medic" while he knelt and bandaged his own leg, the bandage filling the whole bar over about 11 game minutes, far past the roughly 24 points that lift the leg over his knock-out point; he stood only when the bar was full and the goal turned to Relaxing, and in the next 86 game minutes he never fell or treated again while the flesh healed from -63 to -61). What hands the treatment to the Medic goal is not in the decoded functions (row 269 is urgent and wanted at desire 1 while the leg is down, the Medic goal of his `hang out in a bar` package is non-urgent). A leg that stays down when fully bandaged (crushed, or a destroyed leg not cut off, flesh below its negative maximum, until healing lifts it, [cut-off](character-stats.md#cut-off-and-leg-loss)) keeps 103 true, so the goal is chosen again after each treatment ends: the task does not refuse an empty start, its finished test is the base one, false for a never-finished row (`FUN_14032dee0`), and the treatment step reports done when nothing is left to close or bandage (`FUN_14064d800`, `FUN_140649a00`), after which the update ends the task once the robot phase finds no repair kit (`FUN_14050c730`) or, with one, once that phase finds nothing to treat (**Observed**, from the code). The same holds for a robot race of the 16 (Skeleton, P4 Unit, Skeleton P4MkII) with a first aid kit and no robot repair kit: it plans on the kit and the treatment ends at once. Meitou: `AiBehaviour.HealLegs` (`AiSystem.HealLegsDesire`; the threat sum counts 1 per threat, `SenseBlock.ThreatToAllies`), planned from list B by the planner (157 by the sheathing step; 39's provider 13 is no step the engine carries, so the goal waits while Self preservation acts); the think asks (`AiMind.HealLegsAsk`) and `FirstAidSystem.SendGoalTreatments` starts row 269's treatment of the character itself in slot order. While it treats, the think runs the full ladder (`AiSystem.ActOverEngineTask`): a goal below the urgent tier leaves the treatment, another urgent goal that outscores it ends the treatment and is acted out; the treatment runs to the first aid treatment's own end, nothing left to close or bandage (`FirstAidSystem.Apply`), as in the original above, and the serial `FirstAidSystem.OwnLegsStepEnds` ends it earlier only when its list B fails (no first aid kit of its own, a threat within 40 on itself, deep water, a weapon drawn; the arms by `ArmsOut`), as the plan step re-tests a running step's list B. While it treats it kneels, also once the leg holds (`CharacterCold.TreatKneels`): the leg coming back up starts no get-up (`FirstAidSystem.AtTreatment`, [getting up](ragdolls.md#getting-up)), which would hold it 7.45 s with the treatment stopped. The HUD names it "Fixing Legs" throughout (engine choice: the original's switch to "Medic" is not reproduced). An empty treatment restarts on the next think (15 ticks), not at once as the original's replan does. Characters on an engine mind (platoons a code mod holds) never weigh it.
- Meitou (`FirstAidSystem.FindPatient` / `FindSplint`, one finder for the player's jobs, the Medic button, and the NPCs' Medic goal): all five passes. Original data used: the path-failure list is `CharacterCold.Ignored` (the one ignore map, written by pursuits; the finder skips such patients; a treating medic does not note its own failed paths yet: calling `PursuitSystem.NotePathFailure` from `Schedule` made the medic drop its patient in a `--load` run, a stale `PathFailed` flag is the suspect); `isAlly` is `DialogueSystem.RegardsFriendly`, `isEnemy` is `CharacterFacts.RegardsEnemy` (the squad memory tags, then the relation; the memory alone without the aggro part's relation table), `FUN_14059a670` is `DialogueSystem.Helps` (personality included); the cage marked for death is a Kill or Eat job of the medic's squad on that cage (`CaptiveSystem.Jobs`). Stand-ins left: "sensed" is the medic's sight range, "seen or heard" is the entry flag of the medic's aggro sense block (`FirstAidSystem.SeenOrHeard`: pass 1 for an NPC medic in a building, pass 2 for free strangers, pass 4; a patient the capped block lacks is judged by the shared sight test directly), "the same town and building" is `SightMap.LocationOf` (on top included), "the squad home" is the squad's home building (its own, else its town's; a cage in it passes pass 2, and pass 5 runs only in it (on top included), over its cages; a squad without one, the player's, keeps a faction test in pass 2 (so does an outdoor cage) and has no pass 5; engine choice: a prisoner that passes by that faction test alone is skipped while a medic of any squad treats it, as pass 3's slave of no known master is, since the test offers it to every squad of the faction and a camp's guards of many squads all treated one caged slave), the slave test needs `Shackles`, pass 3's slave list is the squad's slave members and the slaves obeying it (`CharacterCold.SlaveMaster`: a slave with no known master counts for every squad of its owner faction), the disguise faction of `isAlly` is not read, the sub-target list is the set of (medic, patient) pairs of running treatments. The sticky pair (a running pair is taken at once with a score of at least 0.95, passes 1 and 2 and the splint finder; `FUN_140269190`, `DAT_1416bc15c`) and the not-being-eaten test (`MedicalState.EatenCountdown`; passes 1, 2 and 4 only, not pass 3, pass 5 or the splint finder) are modelled (**Verified** by decompile of `FUN_14099f690`, `FUN_14099e240`). Not yet modelled: the second relation factor in pass 1 for a patient that is not an ally (`FUN_1406b2460`).

**Observed** in `DecisionSystem.BeginMedicChecks` and `FirstAidSystem.DecisionPatient`, single-player medics share a patient's organic and robot
needs within one decision pass. The look and the starts use separate scores. Positions, relations, kits and claims are checked for each medic.
An order start, a mod task handler or a mod job or goal start or end returns that pass to live health reads before the callback.
Read-only chooser hooks still run per request. Server rounds keep their existing searches.

## Squad AI options

The overview's AI tab, bytes of `DAT_142134690` (**Verified**: CAMERA writer `FUN_1403eb710` / reader `FUN_1403ebf50`, key per byte): +0x110 `heal`,
+0x111 `help`, +0x112 `rescue`, +0x113 `stay`, +0x114 `feed`, +0x115 `share`, +0x116 `sleep`, +0x117 `ditch`, +0x118 `sit`, +0x119 `eject`, +0x11a
`shootfirst`. Captions and tooltips **Verified** in the exe. The AI tab (`FUN_140494ce0`, **Verified**) has nine tick lines (all but `stay` and `eject`, which no
line shows) and a last line "Follow Formation", a `DataPanelLine_DropBox` (`Kenshi_ComboBox`, right edge at 0.97 of the panel) with Random (0), Military (2),
Caravan (1) in that order, tooltip "Formation used when squad members are following a leader", bound to the player faction's FACTION `squad formation`; a change marks every
player squad for a new layout ([squads travelling together](pathfinding.md#squads-travelling-together)). The CAMERA int `formation` holds it, read only when the record has
`ditch`. Meitou: `SquadFormationCommand` sets `World.FactionFormations` (the movement rebuilds the slots when the type changes). New-game values (**Observed**, 511 of the owner's saves): ditch, sleep, sit, share,
feed, eject on; heal, help off (on in 4), rescue, stay, shootfirst off. Meitou: a code mod can give a squad of the player's faction its own options in
place of these (`SquadAiRules.For`, [modding](../modding.md#registration-surface)); a squad without them reads these, as every character does in the original. Readers (**Verified** by decompile):
- **Heal Allies** (+0x110): the medic finder's other-faction test, pass 1 only ([Medic jobs](#medic-jobs)); "Characters with the medic job will also heal characters of allied factions".
- Meitou-only lines after the nine (not in the original): **Heal Neutrals**, a player medic's pass 2 takes any free downed stranger that is no enemy and not carried by one, without the
  not-real faction (Drifters, Vagrants, Slaves), `heals strangers`, class and `FUN_14059a670` tests; an imprisoned one keeps pass 2's own rules; **Heal All**, the same with enemies too; **Heal Players**, the same for a stranger of another
  player faction only (a clan's or the host's, started and not dissolved, never the medic's own: other players' characters without random ones). All
  three take the downed animals of another player faction too (Heal Neutrals only when that faction is no enemy); every other animal stays out of pass 2, as in the original;
  **Heal Carried**, on by default (the original's pass 4, [Medic jobs](#medic-jobs)):
  unticked (`SquadAi.SkipCarried`), a player medic's passes 2 and 4 skip a patient its own faction carries that is neither of its faction nor allied (#1562), with Heal Neutrals on as well. CAMERA bools
  `meitou heal neutrals` / `meitou heal all` / `meitou heal players` / `meitou skip carried`, written only while on; the
  tab's lines shrink to fit the original panel. Code mods' tick buttons come after these ([modding](../modding.md#registration-surface), squad AI tab options) and shrink
  the lines the same way.
- Meitou-only **Haul to storage** line under Follow Formation, only while the world has more than one human faction: Private, Ally or Public, the
  faction default for which other factions' public storages characters pick on their own ([public use](../simulation.md#public-use)); a three-way
  switch in the Meitou UI, a button stepping to the next choice in the faithful one. Production and hauling job rows (`PermaJobs.HasHaulReach`: 87,
  152, 124) also show a per-job reach cycle button that overrides the faction default (`SetJobHaulReach`).
- **Help Allies** (+0x111): the protect-allies finder `FUN_14099ca10` (goals 15, 288; its same-town twin `FUN_14099cf80` is never registered) (sensed (1, 0x208), seen or heard): for a
  player-faction looker each fighting candidate's threat (`FUN_14099a190`) is × `FUN_1409b2380`(d², 10, 1000, 0.1); one of another faction is
  skipped with the option off and squared with it on. Result capped at 1.2.
- **Rescue Allies** (+0x112): the character finder `FUN_1408cd2d0` ([carry-loot](carry-loot.md#32-goals-and-their-target-finders)) requires the
  rescuer's faction only for a player-faction rescuer with the option off.
- **Feed Animals** (+0x114): off, the player characters' eating `FUN_1405d29c0` returns for an animal (vfunc 0x248), and desire `FUN_140597cb0`
  is 0 for an animal.
- **Share Food** (+0x115): in `FUN_1405d29c0` (the player characters' eating), with no food in its own inventory or backpack and (`Character::isWithThePlayer` `FUN_140856bc0`,
  floats +0x4bc ≤ 0, +0x4b8 < 2.25) a character takes food from the backpack of a squad member within 200 units (squared 40000).
- **Shoot first** (+0x11a): turret target choice `FUN_1404374d0`: enemies (sensed 4, 0x210) weigh `FUN_140435d70`(…, 1), unseen × 0.1, the current
  target × 1.5; with none, a player gunner with the option takes sensed (2, 0x210) characters whose faction's type (+0x34) is 0 or 8 or whose
  faction default (+0x60) is below -30; each is scored by `FUN_140435d70` with range factor k 0.6 (`DAT_141696c8c`), unseen x 0.1, current x 1.5, **Verified**, no extra weight. The
  score's own diplomat test: [combat](combat.md#turrets).

## Unknowns

- What the 37 named types without a TaskData row do when an AI_TASK record uses them (the list is in the TaskData registry section), and whether any behaviour of the 147 "goal" types (factory default `Task_Blank`) lives outside this factory.

Row 41 Fighting for master (**Verified**, decompile): desire AI vtable slot `0x178` = `FUN_1406415d0`, the constant `DAT_141682ad0` (2.0); finder `FUN_14059ee50` (a state-1 slave whose owner hand resolves, type 1 or 0x5b, each to a character; the slave's senses filtered by tag mask: bit 12 set, bits 3, 9 and 14 clear, i.e. an enemy of the slave's master that is not down, imprisoned or crawling, [tags](perception.md#sense-tags-who-is-an-enemy); not of the slave's own platoon, `Platoon` vfunc `0xb0` returns 0 for a loaded one; not a slave of the same owner; the attack-on-sight area and post tests `FUN_140599f30` / `FUN_140598630`; best by `FUN_14059e300`). Meitou: `FoeFinder.MasterEnemies` (`AggroSystem.FindMasterFoe`), `AiBehaviour.Fight` desire 2 (`AiSystem.Fights.cs`); the master is the slave's `SlaveMaster` squad, its enemies those its leader regards as enemies (slot 125, `AggroSystem.EnemyOfMaster`). The area test is not modelled. Squad-intact able test `FUN_14079acf0`: the thresholds `DAT_141693ea8` = 0.8 and `DAT_14168a4a8` = 0.2 (doubles); Character `+0x504` is the embedded medical object's `+0xac`, the organic first-aid need ([perception](perception.md#retreat-and-memory)); that is why no instruction writes `+0x504` itself.
