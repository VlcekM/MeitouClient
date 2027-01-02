# Optional fixes

Original behaviour that is faithful but reads as a bug. Each entry gets a setting on the Fixes page that changes it (off keeps the
original's behaviour), or is to get one.

## Long patrols on servers

- **Original** ([patrol task](game/factions-squads-towns.md#off-screen-world)). Saved homeless squads have no home tether.
  The fallback can pick the first eligible active sector anywhere in their biome group.
- **Multiplayer only**. More players can keep a large area active. The [local patrols server option](dedicated-server.md#server-config)
  favours short trips without setting a hard boundary. Single-player keeps the original rules.

## Fogmen carrying captives between nests (#4253)

- **Original** (**Observed**, Kenshi 1.0.65 comparison in [#4253](https://github.com/VlcekM/MeitouClient/issues/4253), without mods):
  Fogmen visiting another Fog Deathyard turn back towards their mission town. Outside the nest they can choose its poles again,
  repeating the trip until they reach a pole or drop the captive ([goals 112 and 281](game/ai-tasks.md)).
- **Fix** ("Fogmen share prisoner poles", `World.FogmenPolesFix`, on by default): a Fogman carrying a living captive can use a free
  pole of its own faction in the current nest even when its mission points elsewhere. Pole positions and reservations stay unchanged.
  **Verified** in `rebirth.mod` by reading Fog Deathyard's faction and debris building links to Fogmen (`18893-rebirth.mod`) and
  Prisoner Pole (`18913-small_changes_otto.mod`). **Observed** in a replay of the #4253 save without mods, a visiting Fogman
  chose a pole in the local nest while its mission still pointed to another nest and locked the captive there.

## Robot replies for organic talkers (#1468)

- **Original** (**Verified**, rebirth.mod records and a headless probe of the #1468 save): the Skeleton Doctor's `skeleton doc` (64667-rebirth.mod) opens
  with 64668, whose `target race` is Skeleton. A Talk from an organic character passes it through a Skeleton squad mate, but the talk stays with
  the talker ([player conversation](game/dialogue.md#player-conversation), [retargeting](game/dialogue.md#retargeting)). The reply 64669
  ("Yeah, my parts are wearing out" / "Yeah, I need some fixing") has no conditions, so the organic talker says it.
- **Fix** (Fixes setting "Hide robot replies from organics", `World.RobotReplyFix`, on by default): hide player replies to a robot-only line when
  the speaker's race is not a robot and none of its limbs is replaced, as DC 79 HAS_ROBOT_LIMBS tests.

## Building window over the extended information panel (#1544)

- **Original** (**Verified**, decompile and the installed layouts): a selected building's own window puts its bottom-left corner on the point the
  HUD stored at its build, just above the collapsed `ExtendingPanel` ([placement](game/ui-screens.md)), whether the ^ button has extended the
  panel or not. The windows (`Kenshi_InventoryGeneric*Window.layout`) are on MyGUI's `Window` layer, above the HUD's `Middle`
  (`Kenshi_MainPanel.layout`, `core_layer.xml`), so the window covers the extended panel's state lines: [UPGRADE], Dismantle.
- **Fix** (Fixes setting "Building window above the information panel", `UserConfig.FixBuildingWindowClear`, on by default): while the panel is
  extended the point is the extended panel's top less 1 % of the screen height; each ^ press moves an open building window still on the old point
  to the new one (a dragged or linked window stays); a window taller than the room keeps its top on the screen.

## Two storage windows at once (#1590)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe`): a storage or container order (`FUN_1407918a0`) closes every inventory
  window, then opens the looter's window and the target's (`FUN_1406e6820` / `FUN_1406e6af0`), neither in the manager's own-window slot
  (`+0xe0`). Selecting a building (`FUN_1405504a0`, `FUN_140729c80`) calls `FUN_1406e6640`, which brings forward a window the building already
  has and otherwise closes only the previous own window and opens the building's beside the target ([inventory windows](game/ui-screens.md)).
  So a storage opened by order and a second storage then selected show two STORAGE windows.
- **Fix** (Fixes setting "One storage window at a time", `UserConfig.FixReplaceTargetWindow`, on by default): selecting another building
  with a window while an order's storage or container is shown closes it and the looter's inventory (a container closes in the world), and the
  selected building's window opens alone, as a left click on it does with nothing open.

## Freed slaves walk back into a cage (#1575)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe` and a headless probe of the #1575 save): Set Free (`Task_ReleasePrisoner`, start
  `FUN_1403570a0`) leaves the slave state and the owner as they are ([locks](game/locks.md#cages-and-beds)), and the order 133 it gives ends at its start
  (`Task_GetOutOfCage` slot 2 `FUN_140355630` marks the task done; slot 3 does nothing then). Nothing on the way tests the freed flag: the obedient-slave
  pass (`FUN_14050e5b0`) loads the master squad's Slave list, and 172's finder (`FUN_1408caaf0`, filter `FUN_1408db510`) takes the nearest free cage of
  the owner's faction, usually the one just left ([Obedient Slave](game/ai-tasks.md#slave-work-shout-and-capture)). The Holy Nation farm slaves
  (`holy slaves`, 43393-rebirth.mod) are owned by `Holy Farm Cage Guards`, whose `Cage Warden` package (5221-gamedata.base) lists `Slave get in Cage`
  0-24, so a slave the player sets free walks back in at once and the cage locks behind it. The event-13 chain's second line, whose three variants
  (3470, 3472, 3474-dialogue-01.mod) carry `change AI` `Escaping slave- run away solo`, comes 2 + 0.12 x length seconds after "I'm free..."
  ([timing](game/dialogue.md)), when the slave is already locked in.
  **Observed** in the original (Kenshi harness, 1.0.65, a Slave Traders' pen loaded from a Meitou-made feedback save, #2144): a player character's Set Free on a
  caged slave left it back in its cage within seconds, its panel `[SLAVE]` (not `[ESCAPED SLAVE]`); a freed slave the save held out in the street (state 1, running
  home) was locked in a pen cage again 1.8 game hours later, still `[SLAVE]`. It becomes an escaped slave only when a looker of its owner's faction sees it escape
  ([escaping slave spotted](game/ai-tasks.md#slave-work-shout-and-capture)) or it leaves its owner's reach.
- **Fix** (Fixes setting "Freed slaves stay free", `World.FreedSlaveFix`, on by default): a release by a player-faction character, or its pick,
  cut or break of the slave's cage lock or shackles (#2693; not while the slave is still locked in a cage), ends an NPC slave's obedience,
  splits it into a squad of its own (job 187 and the split as DA 28 does; a player-faction slave has no thanks-and-escape dialogue and keeps its
  job) and marks it an escaped slave at once, unless it still sits in its unlocked cage (`LockSystem.StayFreeIfSlave`) (#2144: state 2 through the setter, `FixtureRegistry.TagEscaped`, as DA 25 does: the
  owner kept, wanted marker 250 s, the hour stamped). It is then treated as any escaped slave: the owner's guards and slavers who see it
  while marked wanted call it out (event 36) and catch it, its owner's watchers take it up for processing, and it lies low into an ex-slave
  after 12 hours ([carry-loot](game/carry-loot.md#escaped-slaves-lie-low)). 172's finder gives such a slave no cage until it is enslaved again or free (`CharacterCold.SlaveLetOut`), as a
  slave (1), an escaped slave (2) or an ex-slave (3). The status mark "freed" did not hold it: it ends outside every town, and an ex-slave was not covered, so a slave
  freed the day before was found back in a cage and walked in again after each release (#4692). An escaped slave or ex-slave the player lets out of a cage is treated
  the same way and keeps its state. Without the split the line's `change AI` went to the shop's whole slave squad, whose leader may still be caged,
  and the freed slave stood still; a slaver who sees it while the `slave escape` dialogue's 0.33 h repetition limit runs tags it escaping in
  silence (state 2 resets the obedience mark), and it walked back into a cage (#2054). **Observed** (headless probe of the #2054 save, a
  Slave Traders' shop slave let out next to the Slaver Boss): with the fix it runs off out of town (goal 127 Run away hometown). The finder half is for the slavers' shop slaves (Slave
  Traders' `slaves` squads), whose own package `Slave only squad`
  (5344-gamedata.base) lists `Slave get in Cage` 0-24 in its Leader and Slave lists: **Observed** (headless probe of a player save, a Slave
  Traders' slave let out of its cage with obedience ended), it was back in the cage 17 ticks later, before its line switched its package to
  `Escaping slave- work together` (about 110 ticks), after which it follows its releaser.

## A whole squad treats one prisoner

- **Original** (**Verified**, [medic jobs](game/ai-tasks.md#medic-jobs)): the Medic finder's pass 5 (prisoners in the cages of the squad's home)
  and pass 3 (the squad's own slaves) ask no sub-target list, so every medic of the squad takes the same patient: in the original 1.0.65 all 7
  members of a Holy Nation cell block's squad knelt at one cage at once. Pass 1 only lowers a patient others of the squad work on, and squads
  sharing the cage's building as their home all take it.
- **Fix** (Fixes setting "Medics share out patients", `World.MedicsPerPatientFix`, on by default): an NPC medic skips a patient two medics of
  any squad already treat (`FirstAidSystem.MedicsPerPatient`, `Crowded`), in every pass of the finder; one already treating it keeps it. A
  player's medics are not limited.

## Wall tops joined across a parapet (#1566)

- **Original** (**Verified**, harness on #1566's save, [pathfinding](game/pathfinding.md#generator-runtime-and-tool-time-navmesh-building)): where
  an outer wall line meets an inner ring's wall on a slope, the two walkways join over the inner ring's parapet, so raiders who climb the outer wall
  walk along it onto the inner ring's wall top and down the ring's own ramp, past its locked gate.
- **Fix** (to get one): keep a wall's walkway from joining another wall line's walkway across a parapet, so only a ramp or a gate leads from one
  ring into the other.

## Haulers take back a builder's materials (#1675)

- **Original** (**Verified**, the TaskData rows and `haveSomeResourcesFor` `FUN_1405a45f0`, which spares only a last food unit): row 124
  Hauling to has no done states and needs `2 67 1`, row 125 does not commit, and a job higher in the list takes over at the next choice
  ([perma-jobs](game/ai-tasks.md#perma-jobs)), so a builder with a 124 job above its builder job puts back what it fetched from that storage once
  it carries it. A builder with no room for the material passes its builder job over until something makes room
  ([no room](game/buildings-production.md#material-delivery)).
- **Fix** (Fixes page `Builders keep what they fetch`, on by default): [hauling](game/buildings-production.md#hauling).

## Workers fill up while their storage is full

- **Original** (**Verified**, [blocked output](game/buildings-production.md#blocked-output)): at a full crafting bench no storage serves, whether
  none exists or all are full, the operator takes the finished items into its inventory until one no longer fits. At any other full machine it
  stops.
- **Fix** (Advanced settings `Workers carry what no storage takes`, on by default): the operator carries the output of any full machine, but takes
  nothing from a machine or bench while its job list has a "Hauling to" job for a storage or machine that takes the item and is full, so its
  inventory stays free for its other jobs. A job whose target is out of the storage finder's range of the machine does not count, so a miner in the
  wild still fills up. Storages with room are used as before, assigned or not.

## Repair beds for skeletons (#3060)

- **Original** (**Observed**, [bed search](game/locks.md#beds)): the automatic search considers regular beds only.
- **Fix** (on by default, host setting `FixRepairBeds`): carriers try eligible repair beds first for a robot, then regular beds. A repair bed alone
  can enable a robot rescue. Explicit bed orders and characters choosing their own beds are unchanged.

## Leaders get up from bed to reign (#1670)

- **Original** (**Verified**, decompile and the data): a package leader with a throne scores 255 Reigning at 1.0 (desire AI slot 67 and the
  throne finder, both 1.0, [town goals](game/ai-tasks.md#town-goals); weight 1, val2 0) against its bed goal 153's 0.4 x 1 (Rebirth's
  `Cannibals at home- skinbandits THRONE`: `Go home go to bed` 23 to 7 at val2 40). It goes to bed only once the throne's commitment (0.2 to 1 h)
  has run out, and stays there only while 153's commitment (2 to 10 h) runs ([desire and commitment](game/ai-tasks.md#desire-and-commitment)); then
  the throne wins again in the middle of the night. A save keeps neither the current goal nor the commitment
  ([NPC goals across a load](formats/save.md#npc-goals-across-a-load)), so a load gets the sleeper up at once. **Observed** (headless probe of
  #1670's save, the Savant in the skin bandits' HQ at night with the player's squad sent off and back): in bed at 01:21, up for the throne at 04:15; laid
  in bed and saved, up at the first think after the load.
- **Fix** (Fixes setting "Sleepers stay in bed", `World.SleepersStayFix`, on by default): an NPC lying in its bed whose bed goal (153, 239) is in
  its hours with a desire above 0 stays committed to it (`TierRungs.KeepsSleeping` holds its commitment and task timer a game minute ahead), so
  only a higher tier gets it up (danger, a fight); one lying in its bed with no goal (loaded, or laid in) takes that goal up through the committed
  stop. **Observed** (the same probe with the fix): in bed through the night and across a save and load, up for the throne at 07:00.

## Research queue stuck by a missing prerequisite (#1703)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe`; a headless probe of #1703's save): the drop check (`FUN_14049f320`,
  [queue drag](game/ui-screens.md#research-tab)) refuses a drop when a queued research's unmet requirement is not found earlier in the queue, so
  one queued research with an unqueued unfinished requirement (such as in a loaded save before the queue is pruned) refuses every drop. In #1703's
  save Rain Collector (needs Wells II) and Crossbow Turret Spotlight Fitting (needs Mounted Crossbows II) are queued without their requirements,
  and moving Electrical Crafting from last to first is refused.
- **Also stuck** (#1861, **Verified**: the same decompile; a headless probe of the report's save with the fix off): the check tests the swap of the
  drop's two endpoints, but the drop removes and reinserts, so it accepts dragging a research ahead of a queued prerequisite. In the report's queue
  (Tech Level 2 first, its prerequisite Small House seventh) every drop is refused. From a queue with Small House second and Tech Level 2 third,
  dropping Tech Level 2 onto the first entry is accepted and puts it ahead of Small House; the next drop is then refused.
- **Fix** (Fixes setting "Reorder research freely", `World.ResearchOrderFix`, on by default): a drop is judged by the order it makes
  (`ProductionSystem.KeepsQueuedOrder`): it is refused only when it puts a research ahead of a queued prerequisite that stood ahead of it before.
  An unmet requirement that is not queued, which no order can satisfy, and a queue already out of order no longer block a drop, and a drop may put
  such a queue right. **Observed** (the same probes with the fix): #1703's move puts Electrical Crafting first; in #1861's queue Indoor Lighting
  dropped onto Storage Boxes: Ore goes second, Small House dropped onto Tech Level 2 goes ahead of it, and Tech Level 2 dropped back onto the
  first entry (ahead of Small House) is refused.

## Animal bodyguards stop with jobs off

- **Original** (**Verified**, decompile, [perma-jobs](game/ai-tasks.md#perma-jobs)): Bodyguard (45) on a character adds a
  Bodyguard job and a Staying close companion on the same target; for an animal receiver the companion is 289 instead of 31. Row 45 has no act of
  its own: it only fights for its charge, and the companion does the following. The jobs switch gates every job but 16, 31, 45, 57, 58 and 250
  (`FUN_14050c1c0`), so with the switch off a person's 31 keeps following and an animal's 289 does not; the jobs list draws the animal's "Staying close" row at
  half alpha ([jobs list](game/ui-screens.md)).
- **Fix** (Fixes setting "Animal bodyguards keep following", `World.AnimalStayCloseFix`, on by default): 289 also runs with the switch off
  (`PermaJobs.IgnoresSwitch(World, TaskType)`), in the job passes and the jobs list's alpha alike.

## Animals never leave a bed

- **Original** (**Verified** by the TaskData tables, [animals in beds](game/ai-tasks.md#animals-in-beds)): no row of the animal repertoire provides
  not-in-bed, so an animal laid in a bed knocked out lies on once it wakes, fights nobody and is hit freely (the "gorillo boxing" exploit).
- **Fix** (Fixes setting "Animals get out of bed to fight", `World.AnimalBedFix`, on by default): an NPC's animal leaves a bed when its danger score is above 0 (the bed danger that gets a person up through goal 208: attacked, an enemy sensed, an alarm of its town near, a stranger in its home). A player's animal leaves it when somebody attacks it, on an order, and for its jobs or by itself once every part of its body that can heal is above 0.9 of its maximum (#3724; **engine choice**, as is that an enemy it only senses does not get a wounded one up); a wounded one laid in a bed stays there although it has a job such as Follow or Bodyguard (#3844). Damaged robotic parts count only in a Skeleton repair bed that has power, the one bed that repairs them; a crushed limb never counts. A code mod can keep a healed one lying (`IBedRestFilter`, [modding](modding.md)). Else it lies on as in the original (`Repertoire.CanLeaveBed`, `Repertoire.ProvidersOf`).

## Squads stand by their relaxing leader (#2203)

- **Original** (**Verified** by the merged base data and the decompile): rebirth.mod's `town thugs night patrol + day bar` (signal 17, the United
  Heroes League's `UC town racists`) lists Relaxing (214, `obey the AI package (non urgent)`, 8-19 h, weight 100) for the leader only; its Squad list
  holds Protect squad and Follow leader (141). So the members follow the relaxing leader at 0.5 x its `followMe` of 0.1
  ([desires](game/ai-tasks.md#desire-and-commitment)), and the follow update (`14033b350`) reads no seated state: they stand at their formation
  slots round the seated leader ([following](game/pathfinding.md#squads-travelling-together)). **Observed** (headless, #2203's save, Meitou with
  the setting off): the three City Heroes stand 35 to 57 from their seated Hero Boss.
- **Fix** (Fixes setting "Squads relax with their leader", `World.RelaxWithLeaderFix`, on by default): under a package whose Leader list has 214 and
  whose Squad or Squad2 list has 141 without 214, a member's list also holds the leader's 214 goal (its hours and weight) while the acting leader's
  current goal is 214 (`RelaxWithLeader`, `AiSystem.PackageRoles`), so it takes a seat of the squad's bar as a relaxing member does and gets up to
  follow again when the leader leaves. A member with no free seat, or that cannot relax (an animal), follows as in the original.

## Upgrades that owe nothing (#1786)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe` and the base data): an upgrade keeps each delivered amount and caps progress at 50
  ([upgrades](game/buildings-production.md#upgrades)), and a builder works only while `sum(min(delivered, required)) > progress`
  ([construction tick](game/buildings-production.md#construction-tick)). When the new record needs no more of any item than was delivered, progress is
  already at the new target, so the site stays unfinished and no builder ever works on it. Base pairs (Building Materials unless named): Hybrid
  Stone Mine -> II (35 -> 35), Defensive Gate IV -> V (20 -> 10), Double-Barrel Harpoon Turret -> [light] (the same three items), Defensive Wall Ramp IV -> V
  (3 -> 3), Swamp Fence -> Makeshift Wall (1 -> 1). [DOWNGRADE] gets such a site back.
- **Fix** (Fixes setting "Builders finish free upgrades", `World.CoveredUpgradeFix`, on by default): an unfinished site whose materials are all delivered
  is not stalled (`ConstructionSystem.Stalled`), so the engineer job takes it and its first build step completes it; a save with such a site stuck
  is finished the same way.

## Ambient lines block talking to their target (#1899)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe` `FUN_140683f90`, `FUN_140684990`, `FUN_140671c60` and `FUN_14067aa50`):
  even an ambient monologue records its speaker in the target's starter field (`+0x2a0`, [speakers](game/dialogue.md#speakers)), and
  `FUN_140684990` refuses event 1 (`EV_PLAYER_TALK_TO_ME`) without a pending interrupt while that speaker still talks (`FUN_140671c60`).
  `FUN_14067aa50` does not test `+0x2a0`, so the context menu and cursor still offer Talk even while order 12 silently fails.
- **Fix** (Fixes setting "Talk past ambient speech", `World.TalkOverStarterFix`, on by default): event 1 ignores an ambient starter on the
  target and refuses only when an open player conversation with that starter is active (`DialogueSystem.StarterRefuses`).

## Freed prisoners talked to just before stay silent (#2060)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe` `FUN_14067fd80`, `FUN_140685090`, `FUN_140671c60`, `FUN_140684990`): a line
  said as a bubble, also a player conversation's childless last line, clears the owner's ended byte `+0x148` and holds its line object `+0x228`
  until both line timers run out, so the owner counts as talking for the line's time; `FUN_140684990` refuses any event at a talking owner, the
  interrupting set included ([firing an event](game/dialogue.md#firing-an-event)). Event 13, the freed prisoner's thanks, fires once at the
  release, so a prisoner freed while its last line to the talker shows says nothing. Cat (45493-Dialogue.mod, Tower of the Dust King) joins only
  through his event-13 lines (45343 / 45348, DA 18); freed within that line's time after "Then let's get you on that date!" he stands where he
  was freed. **Observed** (headless, #2060's save, Cat put back on his pole): with the talk and Set Free 1 or 100 ticks apart he stayed silent;
  300 or more ticks apart he thanked, followed and joined.
- **Fix** (Fixes setting "Freed prisoners always thank you", `World.FreedThanksFix`, on by default): event 13 goes through the cut-in
  (`DialogueSystem.ThanksCutIn`, `CutIn`), which ends the freed character's own conversation still running and then fires the event.

## A raid led by a prisoner (#4000)

- **Original** (**Observed**, read in the decompile of 1.0.68 `kenshi_x64.exe`, not played): a campaign starts when one of its `special leader`s is
  alive and free (`FUN_1409c4ed0`), but the gathering takes the first one in the list who is in the world (`FUN_1409c5040`), without asking whether
  he is a prisoner, and makes the new squads at his place (`FUN_1409c4150`). `HN Assault (Phoenix kidnap) valtena alive` lists Seta before
  Valtena, so with Seta in the player's cage and Valtena free the raid appears round the cage, inside closed walls, and follows whoever carries
  Seta ([campaigns](game/factions-squads-towns.md#campaigns)).
- **Fix** (Fixes setting "Prisoners don't lead raids", `World.CaptiveLeaderFix`, on by default): `PopulationSystem.GatherLeader` passes over a
  leader whose unique state is 2 (imprisoned), the state the world states read, and the next one leads. With nobody left the squads gather as for
  a campaign without a special leader. A raid already gathered keeps its leader, also when he is captured on the way. Off keeps the
  original's choice.

## Slave hunger flickers at the floor (#756, #1931)

- **Original** (**Verified**, decompile of `FUN_14088a8f0` and `FUN_14064da70`, and in-game harness on 1.0.65,
  [hunger and starvation](game/character-stats.md#hunger-and-starvation)): the free-food check runs before hunger drain, so a character at its
  floor (`1.0` for a slave, `2.0` for an NPC prisoner) drains just below the floor on one tick and digests back to it on the next. The HUD reads
  live hunger with `< 1` and `(int)(hunger * 100)`, so a slave at 100 alternates frame to frame between "Starving" (99) and "Hungry" or "Wounded"
  (100).
- **Fix** (Fixes setting "Steady slave hunger", `World.HungerFloorFix`, on by default): `MedicalState.TickHunger`
  (`MedicalContext.HoldHungerFloor`) stops positive hunger drain at `HungerFloor` when hunger is already at or above the floor, so characters kept
  fed by free food stay at their floor without dipping below it. Characters below the floor still recover through the stomach buffer as normal.

## Beds without use nodes (#2129)

- **Original** (**Observed**: decompile reading of `FUN_140549720` and a headless probe of #2129's save under its load order, no harness run;
  [lie spot](game/locks.md#beds)): a bed is lain in at its nearest `Node Use` instance, or at its position marker facing its own yaw when it has none.
  `sleepinbed` holds the pelvis 11.8 to the body's side, which the base `Bed`'s two nodes (Z +11.18 and -11.05) cancel; from the origin the body lies
  across the foot of the mattress. Town Furniture Variety (workshop 3847396949) swaps the town's `Bed` for 102 `Bed (lived-in, ...)` copies that keep
  `bed1_part` and the `sleeping` functionality but hold no instance, so their sleepers lie across. Old Bed, Camp Bed and Fish Bed have none either.
- **Fix** (Fixes setting "Sleepers lie along mod beds", `World.BedNodeFix`, on by default; Meitou's, not the original's behaviour): a bed with no nodes
  of its own uses the nodes of the bed that lists the same first part and plays the same clip (the lowest record id when several do), placed by its own
  `scale` (`BedNodeDonors`). The probe's `sleeper` mode shows the lent nodes. It catches the 102 `Bed (lived-in, ...)` copies; Old Bed, Camp Bed, Fish
  Bed and Town Furniture Variety's 103 `Camp Bed (lived-in, ...)` copies have no such donor and stay as they are, and so does a bed with nodes. Off keeps
  the original's lie spot.

## One-armed brawlers never strike (#2189)

- **Original** (**Observed**: decompile of the chooser `FUN_140888030` / `FUN_1408876d0`, limbs `FUN_140886030`, arm bytes `FUN_140649320`, and a headless
  probe of #2189's save with the base load order, no harness run): an unarmed person under martial arts 5 whose left arm is out has no attack, so it and a
  foe in the same state face each other and never swing ([consequences](game/combat.md#attack-technique-choice)).
- **Fix** (Fixes setting "Kick with an arm out", `CombatSystem.ArmOutKickFix`, on by default): such a fighter kicks ([the fallback](game/combat.md#attack-technique-choice)).
  **Observed** (the same probe, its `fight` mode run with the fix set on the combat system): the Dust Bandit's first "ma kicklow" landed and the fight ended. Off keeps the standoff.

## Floaters across the map (#2192)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe`): a hit's floater is made only within 4000 units of the camera
  (`FUN_1406508d0`, [damage floaters](game/ui-screens.md#8-damage-floaters)). A farm harvest's "Failed" (`FUN_1400e59e0`) and the "Ate"
  label (`FUN_1405d0780`, whose camera-distance test gates only the eating sound) are made with no distance test, and neither the label's update
  (`FUN_1406ea9f0`, run for every label by `FUN_1406ea070`) nor the world-to-screen step (`FUN_1409b2190`) culls by distance.
  **Observed** in Meitou (the #2192 feedback save): a farm being harvested at the player's base about 45 km from the camera floated "Failed"
  near the horizon in its direction.
- **Fix** (Fixes setting "Floating text only nearby", `UserConfig.FixFloaterRange`, on by default): every floater kind is held to the hit's
  4000 units from the camera eye when the interface takes it from the world's queue (`DamageFloaters.OutOfRange`); off, only a hit's is, as in the original.

## Sold items survive a shop restock (#2262)

- **Original** (**Verified**, decompile of `FUN_14095b210`, `FUN_14095a5b0` and `FUN_14074a5b0`, [building shops](game/economy.md#building-shops-observed-decompile)):
  when a building shop restocks, it unlocks all of its stock containers, filters them to the containers that can accept at least one entry from the
  shop's vendor lists, and clears only those usable containers (keeping unique items). Any other stock container in the shop, such as a Weapon Cabinet
  or Weapon Display in a General Shop that does not sell weapons, is never cleared, so items the player sold into it remain across restocks.
- **Fix** (Fixes setting "Shop restock clears all containers", `World.ShopRestockClearFix`, on by default): `TradeSystem.RefillBuilding` clears
  non-unique items from every stock container in the shop on restock (still preserving unique items). Off keeps the original's usable-only clearing.

## Slavers cannot pay for slaves (#2615)

- **Original** (**Verified**, decompile of `FUN_1407281c0` and `FUN_1406a7740`, [slave windows](game/economy.md#12-slaves-prisoners-animals)): the Selling
  Slaves window (DA 41) allows a sale only when its total is within the slaver's squad purse, and the confirm never takes from that purse.
  **Observed** (base data, #2615): the Slaver Boss squad templates carry no money, so nobody can be sold through the window; base dialogue sells a
  carried captive through DA 25 at a flat 400 instead.
- **Fix** (Fixes setting "Slavers pay for slaves", `World.SlaveSaleFix`, on by default): `CharacterTrading.BuyerMoney` counts the slaver's money as at
  least the price of every row the window offers, so any selection can be sold; the purse is still not taken from. Off gates by the purse alone.

## Failed stealth KO ignored by neutral NPCs (#2683)

- **Original** (**Verified**, decompile of `Task_StealthKO` `FUN_14034cd80`, `FUN_1405cb0a0`, `FUN_14050df10`, and `rebirth.mod` records): a missed
  stealth knock-out fires event 56 (`ASSASSINATION_FAILED`), tags both squads `TEMP_ENEMY`, and pushes the attacker via `Character::attackTarget`
  (`FUN_1405cb0a0`), whose entry is cleared by the sense pass before `32 Self preservation` scores. A neutral faction that does not book crimes and
  lacks `Attack enemies` on its leader (such as `Mad Cat-Lon`, faction `Second Empire Exile` at default relation 0, `not real = true`, `offers bounties = false`,
  leader AI `throne room / king 24hr nosleep ambush`, dialogue `mad cat-lon` with 6-hour `repetition limit = 2` on events 3 and 66) never retaliates
  unless its speech fires `DA 6` / `DA 56`, allowing repeated free assassination training.
- **Fix** (Fixes setting "Failed stealth KO provokes retaliation", `World.StealthKoRetaliationFix`, on by default): `CarrySystem.StealthKo.Missed`
  records a 20-second direct provocation (`AggroSystem.Provoke`, `SenseBlock.Provoked`) on an awake, non-friendly, uncaged NPC victim so the attacker
  stays on `SenseBlock.Threats` while sensed and `32 Self preservation` answers (fighting back or fleeing). Off keeps the original's push-only
  behaviour.

## Hungry robots never eat

- **Original** (**Verified**, merged base data `Newwworld.mod` and `FUN_14064da70`): two base `RACE` records carry `is robot = true` alongside a
  positive `hunger rate`, `Hive Queen` (`57335-Newwworld.mod`, `hunger rate = 3`) and `Crimper` (`65260-Newwworld.mod`, `hunger rate = 5`); every
  other base robot race has `hunger rate = 0`. Hunger drain (`MedicalState.TickHunger`) reads `hunger rate` rather than `is robot`, so a Hive Queen
  without free food (imprisoned by the player or in a player squad) drains hunger at 3x rate and starves at 0, while the robot gate in `FeedSystem`
  and `TownDutySystem.NpcFoodDesire` skips every `is robot` race so skeletons do not fetch food.
- **Fix** (Fixes setting "Hive Queens can eat", `World.HungryRobotsEatFix`, on by default): `FeedSystem.CanEat` allows robot races with
  `HungerRate > 0` to eat from inventory, backpacks and the ground (`FeedSystem.SlowWorld`, `FeedSystem.EatDesire`) and to fetch food from storage
  (`TownDutySystem.NpcFoodDesire`), while zero-hunger-rate robots still do not eat or fetch food. Off gates eating on `!race.IsRobot` alone.

## Full bags cannot eat from a food store

- **Original** (**Verified**, [state 82](game/ai-tasks.md#statetype-ids), [244](game/ai-tasks.md#perma-jobs),
  [eating](game/character-stats.md#eating)): 243 starts only when the bag has room for the item 244 would take. Without room the plan ditches
  cargo first (114, 93). Eating then bites from the character's own items or backpack, not from the store. Any item that fills the grid does
  this: Greenfruit (`42309-changes_otto.mod` in `rebirth.mod`: `item function` 0, 3 x 3, `stackable` 1), Wheatstraw (`1913-gamedata.base`:
  `item function` 0, 5 x 5, `stackable` 1), Raw Iron (`1866-gamedata.base`: `item function` 0, 3 x 4, `stackable` 1; `rebirth.mod` 2 x 3) and
  Steel bars (`579-gamedata.base`: `item function` 0, 6 x 1, `stackable` 1) are not food, so they fill the grid and do not count as carried
  food. A bag with no room for the take, and nowhere the ditch step will put the cargo, leaves the character idle and hungry.
- **Fix** (Fixes setting "Eat from a food store with a full bag", `World.FullBagStoreEatFix`, on by default): when the take would not fit and
  the character is hungry and the store holds a meal it would bite (`FeedSystem.StoreBite`), 243 still starts, with no ditch first (`TownDutySystem.FoodRoom`). At the store, if
  the take still moves nothing, `FeedSystem.EatFromStore` takes one bite from the store's inventory and leaves the bag as it is. Off keeps
  the original's room test and ditch-or-idle path.

## Colourable armour and backpacks marked `dont colorise`

- **Original** (**Verified**, merged base data `gamedata.base`, `Newwworld.mod`, `Dialogue.mod`, `rebirth.mod`; [clothing colours](characters.md#clothing-colours)):
  32 of 142 base `ARMOUR` records and 3 of 16 base `CONTAINER` records have `dont colorise = true` even though their material ships a `color map`
  texture (including `Samurai Armour`, `Armoured Rags`, `Armoured Rag Skirt`, `Cargopants`, `Halfpants`, `Monk Robe`, `Monk Pants`, `Ninja Rags`,
  `Small / Medium / Large Backpack` and 13 helmets on `helmets_masks_HI.dds`). Because `dont colorise` suppresses dye display, 34 base `CHARACTER`
  records carrying a faction or character colour scheme (such as `Holy Priest`, `Ninja Guard`, `Samurai`, `Elite Hunter`, `The Vault Warden`) and
  player-crafted copies wearing a faction dye show those pieces undyed.
- **Observed** in Meitou (Advanced, "Dye all colourable player gear"). Off respects `dont colorise`. Per item lets player factions opt in
  on individual pieces with a colour map. On shows dye on all such player gear by default. Normally dyeable gear starts enabled in all modes.
  The drop below the inventory eye toggles dye on that item; resetting custom faction dye or disabling faction dye on a normally colourable item restores the item record's own `color` (e.g. Thieves' Backpack black, #3702) instead of leaving it undyed. Its explicit choice (`meitou dye`) travels with it and overrides client defaults
  for everyone who sees it, including when PvP reveals hidden gear. The eye still controls whether the gear itself is visible.
  On servers, `--dye-all-gear <off|per-item|on>` (`dyeAllGear` in `meitou.server.json`, default `per-item` in Clans and `off` in Co-op) overrides this setting for every
  client (`WorldRules.DyeAllGear`, shown as "Overridden by host", to the host as "Set when hosting starts"), and `off` blocks enabling dye on
  `dont colorise` items server-side.
  A config file from before 0.28.1 whose `fixColouriseAll` (the switch's earlier name, on by default) is on
  has the setting turned on when it is read (`UserConfig.MigrateDyeAllGear`, layout 9; #2690).

## Shots through a closed gate (#2949)

- **Original** (**Verified** with the harness, [line of fire](game/combat.md#line-of-fire-and-the-hit-shape)): door parts are in neither the line of
  fire's nor the bolt flight's mask, so crossbowmen and turrets shoot through a closed, locked gate and their bolts hit.
- **Fix** (Fixes setting "Gates stop shots", `CombatSystem.GatesStopShots`, off by default): a gate's leaf that is whole and less than 0.6 open (as the
  navmesh counts it shut) stops the line of fire, the closing ray and bolts as a building does, an upright rectangle at its closed place
  (`GateLeaves`, `CombatSystem.ShotHit`): a crossbowman walks closer instead, a turret holds, a bolt lands on the leaf. Other doors and sight are
  unchanged. The server's value rules in multiplayer. Off keeps the original's shots.

## Prosthetic unarmed damage bonus does nothing

- **Original** (**Verified** in `docs/game/character-stats.md` "Limb replacements and robots" and `docs/game/combat.md` "Weapons and damage"): a
  LIMB_REPLACEMENT's `unarmed damage bonus` (and `unarmed damage bonus 1`) is read into the limb item and shown on its tooltip as
  `-Unarmed damage bonus`, but no unarmed combat formula reads it.
- **Fix** (Fixes setting "Prosthetic unarmed damage bonus", `World.LimbUnarmedDamageFix`, on by default): `MedicalState.UnarmedDamageBonus` sums the
  truncated int bonus across all fitted arm and leg prosthetics, and `DamageFormulas.Unarmed` adds it to the fist blow's total before clamping to 1,
  splitting cut and blunt, and applying multipliers (used by combat hits, executions, door bashes and the HUD damage figure). Off leaves the bonus
  unused, as in the game.

## Removing a prosthetic leg knocks the character out

- **Original** (**Verified**, decompile of `FUN_140649320` and `FUN_1405c7e20`, [cut-off and leg loss](game/character-stats.md#cut-off-and-leg-loss)):
  whenever a standing character (`PS_NORMAL`, posture 0) has a leg at collapse stage > 0 (stump, crushed or under the KO point), `reassessCollapseMode`
  transitions posture 0 to 2 and `setProneState` unconditionally writes 3.0 to `knockoutTimer`. Unequipping a fitted prosthetic leg leaves a stump
  while posture is still 0, so the next medical tick knocks the character unconscious for 3 s; waking near enemies with no conscious ally enters
  playing dead, and ordering get-up after refitting the leg pays Toughness XP repeatedly without taking a hit.
- **Fix** (Fixes setting "Removing a prosthetic leg doesn't knock you out", `World.ProstheticLegKoFix`, on by default): `MedicalState.RemoveReplacement`
  marks a removed leg (`MedicalContext.NoProstheticLegKo`) so `MedicalState.LegCollapse` transitions straight to crawling (posture 2) without writing
  the 3 s knock-out timer, including when a standing character swaps in a damaged prosthetic leg. Combat blows, dismemberment, wounds and rack damage
  to a leg still apply the 3 s knock-out. Off keeps the original 3 s knock-out on prosthetic leg removal.

## Dogs run off with limbs (#3726, #3935)

- **Original** (**Verified**, decompile of 1.0.68 `kenshi_x64.exe`): a dog with a severed limb in its mouth plays in random legs of 1000 to 1400
  from where it is (`Task_DogLimbRunningPlay`, update `FUN_140336820`), with nothing that holds it near its squad, and neither the fetching
  (`FUN_1409993a0`) nor the play's nor the chase's desire (`FUN_140599720`, `FUN_140599800`) reads the Hold order. The Bonedog race lists the three
  goals as urgent, which the chooser weighs before orders and jobs ([dogs' limb play](simulation.md)). So the player's young dogs (age up to 0.95;
  grown ones only fetch a limb to eat when hungry) run far off with limbs, on Hold too.
- **Fix** (Fixes setting "Player dogs play near their squad and obey Hold", `World.DogPlayLeashFix`, on by default): a player's dog plays in legs of
  80 to 180 round its nearest awake squad mate (`CaptiveSystem.StepPlay`), and on Hold it fetches no limb, does not play and chases no other dog
  (`HeldFromPlay`). Animals of others always keep the original's rules. Off keeps them for the player's too.

## A leftover that does not fit stops a bench (#3932)

- **Original** (**Observed**, read in the decompile of 1.0.68 `kenshi_x64.exe`, not played): a worker at a bench whose output is full empties it by
  `Task_EmptyMachine` (`FUN_14033cd10`): of the finished item and the leftover ingredients it takes the first one a storage of the town wants. With no
  room for that one the task fails (`FUN_14050c890`, `+0x26d`) and is planned again the same way (`FUN_14050d080`). So with no storage for the
  finished item, a storage for the leftover and a pack too full for the leftover, the worker never takes the finished item, though that would
  fit, and the bench stands still ([bench take](game/buildings-production.md)).
- **Fix** (Fixes setting "Workers skip leftovers that don't fit", `World.LeftoverSkipFix`, on by default): `ProductionSystem.TakeWanted`
  passes over a wanted item the worker has no room for and, with none left it can take, takes the finished item before another leftover, so the
  bench gets room. Off keeps the original's choice.

## Guards carry prisoners past the jail

- **Original** (**Verified** by decompiling `FUN_1405a51e0` and `FUN_1405a0f10`): a guard can keep an overlapping outpost as its
  [status town](game/carry-loot.md#the-status-town) all the way home. [Cage goals](simulation.md#town-duties) score zero while that town
  differs from the guard's mission town.
- **Fix** ("Guards stop passing bodies", `ArrestSystem.LiftFix`, on by default): a bounty guard can choose a cage despite an outpost status
  when its mission is its home town and its position resolves to that placed town. This leaves the status town and cage search unchanged.
  **Verified** in `ArrestTests` with overlapping towns, including outside the home town and with the setting off.
- **Original** (**Verified** by disassembly of [DA 29](game/economy.md#117-arrest) and decompilation of
  [goal 112](game/ai-tasks.md#arrest-and-prison-rows) and `FUN_14059e1a0`). A new capture clears the order queue. The lift scores
  zero with full hands. The cage check can count a disguised prisoner as friendly.
- **Guards stop passing bodies** also keeps a second arrest from replacing the current prisoner's cage order. At home, a guard with
  no orders and no cage goal resumes delivery when a cage is free. The guard sees through the uniform of a living captive who has
  a bounty with its faction or is its current or former slave. **Observed** on a multiplayer save at Rebirth near midnight, camera
  over the town centre. Two Holy Sentinels with no cage goal went shopping or stood idle with former slaves, one in disguise.
  With the fix both jailed their prisoners.
- **Original** (**Verified** by decompiling `FUN_14099c110`, `FUN_140335480` and `FUN_140927120`): Remove Home Intruder (223) lifts a
  knocked-out stranger in the squad's home, and 224 carries it past the home's first door. For a home with no door it takes it to the
  [exit point](simulation.md#town-duties) of the home's town, which is the town's centre when it has no gates. Nothing asks whether that
  point lies in the home itself. **Observed** in Meitou on the #4626 save: the Genesis mod's Scraphouse has its centre inside the doorless
  factory its guards live in, so three guards laid the same bodies down and lifted them again about every second.
- **Guards stop passing bodies** also leaves such a body where it lies (`TownGoals.BackInHome`). A guard who can cage it still lifts it and
  takes it to the cage. **Observed** on the same save: the guards kept to their posts and the bodies stayed down.
- **Guards stop passing bodies** also skips goal 254 kidnapping outside war assaults when neither the character's running lists nor any other
  slotted package on its blackboard carries a cage or throw-out destination goal (`KidnapGoals.TownFactor`, `TownGoals.NowhereToTakeOnBlackboard`).

## Town guards ignore resident shops of another faction

- **Original** (**Verified**, merged base data `rebirth.mod` and decompile/simulation rules): `mini robot workshop adv` (Mongrel, `95790-rebirth.mod`)
  and `mini robot workshop expensive` (Heng and Heft, `64665-rebirth.mod`) spawn with `faction = Skeletons` (`42088-rebirth.mod`) and a single
  `Skeleton Doctor` with no shop guards. `Skeletons` has relation 0 with `Mongrel` and `United Cities`, `fundamental type = 9` (`Adventurer`), no
  `legal system`, and `offers bounties = false`. Because the shop is not allied (`< 50`) with the host town, guards ignore theft, looting, fencing
  and kidnapping against it (`CrimeSystem.React`, `cares = Friendly(wf, vf)`), alarm investigators skip its suspects (`CrimeSystem.LookForSuspects`),
  `Protect allies` (`15`/`288`) does not defend it (`AiSystem.ScanAllies`), and neighbouring shops in the same town bypass the fence roll
  (`TradeSystem.FenceOdds`, `FundamentalType.Adventurer` returning 100% fence chance before the same-town check). Neutral guest shops such as
  Tech Hunters' `Adventure shop` (`64655-rebirth.mod`) in Shek and United Cities towns are similarly unprotected by city guards.
- **Fix** (Fixes setting "Town guards protect resident shops", `World.TownProtectsShopsFix`, on by default): `CrimeSystem.IsProtectedTownShop`
  treats any housed, non-hostile, non-bandit, real resident trader squad that does not buy stolen goods as protected by its own town. Town guards
  (`LawEnforcement` or `Military` standing in their own home town) witness crimes against those shops (`CrimeSystem.React`), answer alarms
  against their thieves (`CrimeSystem.LookForSuspects`) and defend them under `Protect allies` (`AiSystem.ScanAllies`), and neighbouring
  non-fence shops in the same town apply the same-faction fence penalty (`TradeSystem.FenceOdds`) instead of the `Adventurer` bypass. Off keeps
  the original faction-only checks.

## Regenerating squads replace survivors

- **Original** (**Verified**, disassembly of `FUN_1404ffad0` and `FUN_14092a020`): when a town or nest platoon marked for regeneration enters the
  world, the game deletes its surviving characters and rebuilds the entire squad from its template, losing renamed or edited survivors.
- **Fix** (Fixes setting "Regenerating squads keep survivors", `World.RegenerateMembersOnlyFix`, on by default): when a regenerating platoon still
  has living members (`PopulationSystem.HasLivingToKeep`), it spawns its survivors as saved or stored and only spawns its missing template members
  (`PopulationSystem.TopUpRegenerated`, promoting a saved platoon via `AdoptSaved`). Wiped squads still regenerate from scratch. Off keeps the
  original full replacement.

## Groups split up and leave slow members behind

- **Original** (**Observed** in play): each character of a move order searches for itself, so a group can take different ways round an obstacle.
  In Group speed all are given the slowest one's top speed, but a race with a low acceleration (Garru) reaches it much later and stays behind.
- **Fix** (Fixes settings "Groups keep to one route", with "Smarter group routes" below it, and "Groups wait for slow members", on by default, and
  "Start and turn alike", off by default; `UserConfig.GroupTravel`, not on servers): [group travel](game/group-travel.md).

## Long routes lead into dead ends, and orders out of reach are dropped

- **Original** (**Observed** in play): a long trip can turn back from a dead end more than once, and a move order to a place that cannot be reached
  is dropped.
- **Fix** (Fixes settings "Better long routes" and "Walk as near as possible", `UserConfig.GroupTravel`, on by default, not on servers):
  [long routes and goals out of reach](game/group-travel.md#long-routes-and-goals-out-of-reach).

## Raids activate and announce inside bases

- **Original** (**Verified**, decompile of `FUN_140929560`, `FUN_140506d30`, `FUN_1409c70f0` and `FUN_1404ffad0`; [factions](game/factions-squads-towns.md#campaigns)):
  a player outpost's waypoint (`Town::getPositionOutsideTownGates(200)`) walks its `is gateway` set in last-built order and takes the first gate
  whose own code is 0 or unknown, ignoring approach side and inner partition gates; state 131 (`atPackageTarget`) checks `< 250` from that `+200`
  point without checking whether the speaker stands inside walls; phase-0 arrival requires `< 0.8 × radius` from the centre even when the outer
  gate sits farther out; and `FUN_1404ffad0`'s activation repair runs only when the squad's own position already has gate code 0 inside the player
  town, leaving squads whose anchor lies inside walls untouched.
- **Fix** (Fixes setting "Raids wait outside outer gates", `World.RaidGateFix`, on by default): `TownExit` classifies outer vs inner partition
  gates on player outposts (accepting reversed outer gates facing outward, orienting unsealed/unlabelled gates outward, falling back to the
  outermost gate rather than the centre, and picking the qualifying outer gate nearest the approaching raid); `AiSystem.PlanContext.AtPackageTarget`
  tests the leader's `WarPoint` and refuses characters inside sealed walls; `PopulationCampaigns.Arrived` also accepts standing within 250 of that
  outer gate; `PopulationRoaming.EvictFromPlayerBase` relocates non-player stand-ins out of sealed player walls (and phase-0 campaigns out of gated
  target outposts) to walkable ground outside the nearest outer gate before spawning members (sparing captives, dead squads, town-bound residents,
  wild squads, and non-campaign contracted allies/mercenaries); and `MoveOutOfPlayerWalls` also repairs inside-walls members when the squad's
  code-0 place sits outside the outpost's radius. Off keeps the original behaviour.

## Traders Backpack Large absent from backpack shops

- **Original** (**Verified**, merged base data `gamedata.base`, `Dialogue.mod`, `rebirth.mod` and `__world reactions Slavers.mod`):
  `Traders Backpack Large` (`1499-gamedata.base`) is worn by five trader `CHARACTER` templates (`Holy Armour Trader`, `Holy Hat Trader`,
  `Boot trader`, `Boot trader holy`, `Clothing trader holy`) and appears in no `VENDOR_LIST`, so players can only obtain it by knocking out
  traders. Meanwhile `Large Backpack` (`1012-gamedata.base`) is stocked in `adventure shop` (`50386-rebirth.mod`),
  `adventure shop (low food)` (`1533537-__world reactions Slavers.mod`), `item vendor adv` (`1028-gamedata.base`) and
  `item vendor std` (`1029-gamedata.base`).
- **Fix** (Advanced setting "Trader backpacks in shops", `World.TraderBackpacksInShops`, off by default): `VendorTables.Build` appends
  `1499-gamedata.base` at the same weight as `1012-gamedata.base` to any vendor list that already stocks `1012-gamedata.base` without
  `1499-gamedata.base`. Off keeps the original vendor lists.

## Builders share material demand

- **Verified** (original task analysis in [material delivery](game/buildings-production.md#material-delivery)): a building fetch takes up to two units.
- **Fix** (`Builders fetch all they need`, `World.FetchAllFix`): active builders share outstanding demand, including carried loads and pending fetches;
  pickup is capped to that demand. Interrupted tasks release their derived claims. Off preserves the original two-unit building fetch.

## Rocks over buildings (#4311)

- **Original** (**Verified**, the [town and building tests](formats/foliage.md#records) of the mesh placer): a rock with `avoid towns` is left out
  within the outpost's `no-foliage range` (1000) of its centre, and nothing tests for buildings. The centre is the mean of the houses and gates
  ([outposts](game/buildings-production.md)), storages not counted, so a house built or dismantled can move it off a rock whose place has been built
  on: the rock is placed over the building at the zone's next paging. Meitou places the zone again at once.
- **Fix** (Fixes setting "Rocks stay out of buildings", `World.BuiltRocksFix`, on by default; on a server the server's, `WorldRules.BuiltRocksFix`):
  `BuiltOverRocks` places the zones round each player building without towns and keeps the solid `avoid towns` copies the building stands in: the
  rock's mesh reaches into the prism of the building's footprint or encloses its middle; a plant counts by its root. Resource rocks are left alone.
  They join the outposts in the one list the drawn foliage, its sounds, the navmesh and the collision are placed with, and leave it when the building
  goes. Sites count from their placing, buildings inside others and town houses do not. A load looks for those round
  the player before it builds the first zones, so they need no second build. A rock that stands when a building is placed into it goes too.
  **Observed** (new game, `Rock FSmoothBoulder05` at -8726, 39644, a Storage: Building Materials on its place, two Small Shacks that move the centre
  from 447 to 1367 away): without the fix the boulder covers the storage in the picture and the navmesh; with it the place stays free, across a save
  and a load and on a client whose own setting is off, and the boulder is back once the storage is dismantled.
