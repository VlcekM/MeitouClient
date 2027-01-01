# Audio

How Kenshi drives its sound, and how Meitou plays it. The bank and WEM formats are in [formats/wwise-bnk.md](formats/wwise-bnk.md); this
page is the runtime: what the game sends to Wwise, and Meitou's player (`src/Meitou.Game/Audio`). Only the ambience (biome beds, weather beds) and the music
play from the games' own rules (in the viewer and the game); the player also does pause ducking, game objects with 3D positions, attenuation and reverb,
and the game's settings menu has the audio sliders. The game also plays the interior ambience and the building emitters (campfires, torches, water tanks). The characters (footsteps, combat, voices) and the interface sound too, as do the sky beams (effect emitters), the robot spiders and the movement of manned turrets.

The facts about the exe come from its decompiled camera update and audio manager, traced 2026-10-10 (functions named per claim). Facts
about the banks are checked against the 24 banks of the Steam install.

## The pieces, simply

- **Banks** hold the recordings (Wwise Vorbis WEMs) and the instructions (events, containers, curves). See the format doc.
- **The game** only posts **event names** (`Enter_Desert_Day`), sets **game parameters** (numbers like `Camera_Zoom`) and **states**
  (`Time_in_Game` = `Day`); Wwise does the rest from the bank.
- **Meitou** reads the banks, converts the recordings to Ogg Vorbis and decodes them as they play (NVorbis), interprets the instructions
  in its own player, mixes everything in software to one stereo stream and hands it to the sound card through OpenAL Soft.

## What the game sends (Verified (decompiled) unless marked)

The ambience is run each frame from the camera update (strategy camera `FUN_1406b0f90`, free camera `FUN_1406b0960`, both ending in
`FUN_1406b0140`); the audio manager is the global `AudioSystemGlobal` object. The camera has a **pivot** node and an **eye** node (a child
of the pivot at the zoom distance).

### Biome ambience

- The biome is the BIOME_GROUP (weather region, `areasmap.tga`) **under the pivot**; its `ambience` field (enum `Ambience`: Ashlands,
  Boneyard, Canyons, Coast, Desert, Forest, Jungle, Plains, Swamplands, Tarsands; default Desert) names the bank `SFX_Amb_<name>`. Its
  `music` field (enum `BiomeMusic`: Dunes, Savanah, Swamp, Tarsands, None) picks the music in the same step. Base game: 74 regions; Plains
  15, Desert 14, Canyons 12, Coast 10, Boneyard 7, Tarsands 5, Forest 4, Swamplands 3, Ashlands 2, Jungle 2 (Verified, records).
  The Crater and Border Zone are Canyons, Shun is Coast (Verified, records). `Enter_Canyons_Night` starts layer `0C07AA21` (two loops) and
  random one-shots `221D4A37`; the loops are tonal, peaking near 1.5-2 kHz and 4.5 kHz like an insect chorus, the day loop is low wind
  (Observed: band energies of the exported wems), so crickets there at night are the data's.
- **Day** is `sunrise < hour < sunset` strictly (GLOBAL CONSTANTS, 5 and 23; `FUN_14066cb20`), otherwise night.
- Each frame the game compares one number, the biome index with bit 8 set at night, with the last (−1 at start). No delay, no hysteresis.
  On a change: if the biome changed (not only the time), `Leave_<OldBiome>`; then `Enter_<Biome>_Day` or `Enter_<Biome>_Night`. So day to
  night inside a biome re-posts `Enter_` with the other suffix and no `Leave_`; the night event's actions stop the day beds (10 s fade)
  and start the night ones.
- When the biome's bank is not loaded yet, the game loads it first and posts `Enter_` afterwards. **Bug in the game**: on that delayed path
  the suffix is inverted (night posts `_Day`), until the next change.
- **Unloading** (**Verified**, the audio manager's tick `FUN_140258e30` and bank pass `FUN_140259130`): every frame (not while the title screen
  exists, and only once both the ambience state and the music index are set) the current biome's bank gets a deadline of now + 60 s
  (`DAT_141689854`) on the wall-clock stopwatch of [Music](#music). A loaded `SFX_Amb_<Biome>` bank whose deadline has passed (strictly) is
  unloaded, which ends what still plays from it. Nothing is unloaded, music or ambience, while any bank load is pending: one pending word
  (`+0x1d8`) holds the music loads (bits 0..3), the ambience loads (bits 4..13) and the start-up banks (bit 16).
  **A failed load** (**Verified**, the bank pass and its loader `FUN_1402586e0`, which returns bank id 0 when `LoadBank` does not succeed): the
  pending bit is cleared whatever the result, the bank's id stays 0 and nothing is posted (no `Enter_`; for music no `Biomes` switch and no
  remembered `_Play`), so unloads go on. The load is asked for again only at the next state change into that biome (`FUN_140258940`, day/night
  included) or the next music change into that index (`FUN_1402587a0`). **Meitou:** `WwisePlayer.LoadBank` reads a bank whose last load failed
  again; `MusicDirector` drops a failed pending bank with nothing remembered; the ambience's failed load is not pending.
  **Meitou** (`AmbienceDirector.UnloadStale`, called by `AudioSystem.Update` after the music): the same rule on the director's summed real
  seconds; a load pending is the current biome's bank or music bank not loaded yet, and each holds back the other's unloads too. The ten biome banks share four actor-mixers, and Canyons, Forest and
  Plains share a few WEMs (5 Canyons/Forest, 3 Canyons/Plains, 3 Forest/Plains; **Verified**, their DIDX and HIRC ids), so `UnloadBank` keeps an object or recording another loaded bank lists.
- Events go to one game object (100); the listener is the camera **eye** ([listener](#game-objects-3d-and-attenuation): the orientation is broken in the game).
- The banks loaded at start are listed under [Music](#music).

### Music

Traced 2026-10-17 from the audio manager (`AudioSystemGlobal`: biome music `FUN_1402587a0`, bank pass `vfunc_2` `140259130`, tick
`vfunc_4` `140258e30`, init `FUN_140259620`). Event and node ids checked by hashing the names against the banks' events.

- **Which music.** In the same camera step as the ambience (only when a region is found under the pivot) the region's `music` index goes
  to `FUN_1402587a0`; an index outside 0..4 counts as 4. The names come from the exe's own table (`FUN_14025e170`): 0 `Dunes`, 1
  `Savannah`, 2 `Swamplands`, 3 `Tarsands`, 4 = no music (the FCS labels `Savanah` / `Swamp` play no part). Day and night do not matter.
- **On a change** (nothing happens if the index is the same): if the old index was −1 (the first call after start), `MT_Music_Bank` is
  **unloaded**. For 0..3 with the bank `<Name>_Music_Bank` loaded: switch `Biomes` = `<Name>` on object 100, and the id of
  `Music_<Name>_Play` is remembered. Bank not loaded: it is queued for loading, and when it is loaded the switch is set and the id
  remembered. Index 4: the id is cleared. **Nothing is posted on a change**: no `_Play`, and the game never posts `Music_<Name>_Stop` (the
  exe only ever builds `Music_` + name + `_Play`; the four `_Stop` events in the banks are unused).
- **Only a timer starts music** (`vfunc_4`, every frame, skipped entirely while the title screen exists, `DAT_142133320`): when the clock
  passes the deadline, the next deadline is now + F × (0.8 + 0.6 × u), u = `rand()` / 32768 in [0, 1), F = `Music frequency` × 60 s;
  then, if an id is remembered **and** `Music volume` > 0, it posts `Music_<Name>_Play` on object 100. The deadline moves on even when
  nothing is posted (no music biome, volume 0, bank still loading), and nothing checks whether music is still playing, so `_Play` is posted
  again every 0.8-1.4 F. The first deadline is audio init + F (not randomised). Changing the setting moves the deadline earlier if
  now + new F is sooner (`FUN_140258200`), never later.
- **The clock** is a wall-clock stopwatch (`FUN_14025b3b0` on `DAT_1421349b0`, QueryPerformanceCounter, never stopped by anything), so game
  speed, pause, the title screen and loading do not slow it. A deadline that passes during the title screen fires on the first tick after
  it, usually before the camera has picked a biome, so that interval is spent silent: nothing plays music at once when a game starts.
- **`Music frequency`** (settings.cfg, minutes, default 5, slider "Music Frequency (minutes)" 1..20; `FUN_1403e84f0`, `FUN_1403f0260`): at
  the default, music starts every 4-7 real minutes. `Music volume` (default 0.5) → `User_Volume_Music` × 100 (`FUN_140257d80`), at init and
  when the options close (`FUN_1403e7290`).
- **Banks.** At start (bank pass after `Init.bnk`): `MT_Music_Bank`, `SFX_General_Bank`, `SFX_Amb_Weather_Bank`, `SFX_Amb_Indoors_Bank`,
  `VO_Bank`, then `Boot_Up_Game` (`7D68E3F0`, plays the main theme `3A626E51`) on object 100. Biome music banks load on demand, in the
  audio manager's background bank pass (a ThreadWannabe slot; Observed). A biome music bank is unloaded 60 s after it was last current
  (kept alive only while its `_Play` id is the remembered one, and only when no load is pending), which cuts whatever of it still plays
  (Observed: Wwise stops a bank's content on unload). `Radio_Music_Bank`, `SFX_Bank` and the reverb banks are never loaded.
- **Main theme.** Plays from `Boot_Up_Game` on the title screen and is never restarted: the audio manager is built once (`FUN_140259d10`
  from `FUN_14086a960`) and the title screen only by the start-up loading loop (`Main_LoadingStateLoop` `14082b370`); whether a return to
  the menu exists is Unknown. Stopped by `Create_or_Load_Game` (`6455137B`, in `MT_Music_Bank` and `SFX_General_Bank`: a click sound plus
  stop `3A626E51` with a 5 s fade, **object scope** (Stop/3)) posted on the **GUI object 110** when a new game, load or import starts (`FUN_140917400`,
  `FUN_14047b210`, `FUN_14047b2f0`). Because that stop is scoped to the posting object and the theme plays on object 100, **it does not stop the theme** (Verified by the
  action scope numbering, [wwise-bnk.md](formats/wwise-bnk.md#action-3)); the theme ends with the first ambience `Enter_` event (Stop/2, global scope) or the bank unload above.
- **What `_Play` does** (Observed, banks): plays the biome's three layers directly, no `Biomes` switch involved; what they are, how long
  they last and how the day/night switch behaves: [wwise-bnk.md Music](formats/wwise-bnk.md#music).
- **Pause and speed.** `Pause_Game` / `Resume_Game` (`FUN_140787d40`, on object 100, when paused or speed 0 flips) duck the SFX bus
  `59927CD0` to −96 dB and the ambience bus `95836E4C` by −9 dB (1 s), and reset both (3 s); the music bus `BA70EAC8` (child of the master
  bus, −4 dB) is not touched, so music plays on through pause. All four actions use fade curve 4 (linear; `SFX_General_Bank`, dumped with
  `meitou-tools audio`). Volume fades run straight in linear gain, not in dB (Wwise's transitions on dB properties; **Observed** from the
  Wwise runtime's documented behaviour, not checked in the exe): half way through the 3 s reset the SFX bus is at −6 dB, where a dB ramp
  would still be at −48 dB and leave hits near-silent for seconds after every unpause. Game speed sets the state `Game_Speed` (`C2E2475B`) to `Normal` / `x2` /
  `x4` at speeds 1 / 2 / 5 (`FUN_140787e40`, `FUN_140787fb0`); only `SFX_Bank` and `SFX_General_Bank` use it, so speed does not affect music.
- **Not in the game:** combat or danger music, stingers, intensity parameters, indoor rules for music, focus-loss muting
  (`MuteBackgroundMusic` is never called): no such strings or calls in the exe. **Radio:** `Radio_On` (`D272B88E`: stops the biome music
  root `00DBE1E6` over 10 s, plays a click and the radio playlist `34220ED8`), `Radio_Off` (`D0987A94`) and `FCC71927` (stops
  both) are in `Radio_Music_Bank` and `SFX_General_Bank`, but nothing in the exe posts them and it never loads the bank: unused content, so
  Meitou plays no radio either (**Verified**: no "Radio" bytes anywhere in `kenshi_x64.exe`, and none of the three ids as a constant in the decompile).

### Game parameters and states

| Name | Id | Value | Default (Init.bnk) |
|---|---|---|---|
| `Camera_Zoom` | `5FE07BCE` | (eye height − ground height under the eye) / 2000 × 100, each frame; not clamped; not set where there is no ground | 50 |
| `Time_in_Game` (parameter) | `5DBE7335` | **not the clock**: (real seconds mod 600) / 60, a 0..10 sawtooth every 10 real minutes, each frame | 5 |
| `Time_in_Game` (state group) | `5DBE7335` | `Day` / `Night`, set when day flips (`FUN_14066ff60`; seeded opposite so it fires once at start) | - (1000 ms transitions) |
| `User_Volume_Ambient_SFX`, `_Music`, `_SFX`, `_VO`, `_UI`, `Footstep_Volume` | | the settings.cfg sliders (`Ambient volume` …) × 100, at start and when the options close | 50 (Music, SFX, VO 100) |
| `Building_Integrity` | `00C01EF9` | the building's `interior integrity` (0..100) on entering it | 50 |
| `Intensity` | `933E38F4` | per emitter: input × scale + offset; the weather sets wind intensity × wind speed × 0.01 | 50 |
| `Rain_Intensity` | `9637D55D` | the rain level 0..100 ([weather.md](formats/weather.md)) - **not a game parameter in any bank**, so it does nothing | - |

`Camera_Zoom` is the parameter every ambience and weather bank uses: the beds' layers and the one-shot containers have volume curves on
it, so the critters fade out as the camera rises (0 at the ground, 100 at 2000 units up).

### Interiors

Traced 2026-10-17 from the last part of the camera update (`FUN_1406b0140`, with the ambience); **Verified** unless marked.

- **What is tested.** Each frame a physics ray from (pivot x, 40000, pivot z) straight down, the closest hit among collision groups 2 and 13 (mask `0x2004`). Group 13 is the building's `interior mask`
  collision, the indoor trigger hull ([collision.md](formats/collision.md#collision-groups-observed-fun_14055f6e0-and-the-loaders)); group 2 is paired with 9 or 14 in the game's ground-height rays
  (masks `0x204`, `0x4004`), so it is the terrain (**Observed**). So *indoors* means the pivot's X/Z lies inside an interior-mask hull whatever the height, and the highest hull wins. The test does not
  look at the selected character, a roof or the interior view; the pivot is the camera's target, as for the biome. The update is skipped when the ray helper reports failure (no physics scene; **Observed**).
- **When.** The hit object's handle is compared with last frame's (null: nothing hit, or no building). On a change: `Leave_Building` if the previous one was a building (even one without an ambience), then,
  if the new building's `interior ambience` (enum `InteriorSound`: 1 Metal, 2 Stone, 3 Wicker, 4 Wood; 0 None starts nothing) is not None: switch `Indoors` = its name, `Building_Integrity` = its
  `interior integrity`, `Enter_Building`, or `Enter_Building_Big` when `cavernous`; all on object 100. The events also flip the reverbs ([below](#reverb-and-aux-buses)).
- **Data** (base game records, Verified). 603 BUILDINGs; 58 have an interior-mask hull, 38 of those an ambience (Metal 6, Stone 20, Wicker 4, Wood 8) and 20 none; 25 more have an ambience but no hull and never
  sound. Integrity is 100 for most (50 and 70 for some, 0 and 1 for ruins); `cavernous` is set on 17 Metal and 2 Stone buildings. 13 gateways have a hull, none an ambience.
- **Meitou** (`InteriorSounds`; `WorldAudio`). `WorldObjectRenderer.InteriorUnder(x, z)` finds the loaded building whose hull footprint (`InteriorVolume.ContainsGround`) holds the pivot, highest first; the
  volume carries `Ambience`, `Integrity` and `Cavernous` from its record. Gateways keep a hull for this test only (`InteriorVolume.IsGateway`, `ZoneObjects.GateHulls`: `FUN_140551b20` builds the interior object of any building with an `interior` list, no gateway test, **Verified**; they are no room for roof hiding, sight or the view). Differences: destroyed buildings have no hull here (their volumes, `ZoneObjects.Ruins`, only seat a build ghost; the exe's hull would still be hit), each shape of the mask's collision is taken as
  its convex footprint, and a hull whose top lies below the terrain at the pivot's X/Z still counts (the exe's ray hits the terrain first; `ContainsGround` ignores terrain). Rendered (`audio render … Indoors:<name> Building_Integrity=100 Enter_Building`, `Camera_Zoom` 50): about −84 (Wood), −78 (Metal), −84 (Stone), −87 (Wicker) dBFS; integrity 0 is 4 dB louder than 100
  (**Observed**; it fades in over 1 s and `Leave_Building` ends it in 1 to 2 s).

### Point emitters

Traced 2026-10-17: the emitter class (`FUN_140259a80` builds it from an AMBIENT_SOUND record, `FUN_140258410` registers, `FUN_140258cb0` updates, `FUN_1402585c0` / `FUN_1402581a0` start and stop, `FUN_140258c20` sets
power, `FUN_140258260` destroys), the building set-up `FUN_14055c240`, its loader `FUN_14029e0c0` and the production update `ProductionBuilding::vfunc_28`. **Verified** unless marked.

- **The record.** AMBIENT_SOUND (27 in the base game): `emitter` (the `Emitters` switch value; 25 distinct names, all cases of the `Start_Emitter` container, [wwise-bnk.md](formats/wwise-bnk.md)),
  `chance` 0..1, `cutoff` (50; `Sun_Beams` 300), `intensity` 0..1, `efficiency multiplier` 0..1, `needs power`. Users: BUILDING `sounds` (about 50 buildings; each reference's three values are an offset),
  EFFECT `sound` (SkyBeam, venge beam, beam1: `Sun_Beams`), RACE `ambient sound` (the two robot spiders: `Iron_Spider`, on the character's own object), MAP_FEATURES and FOLIAGE_MESH `sounds` (none in the
  base game, Newwworld, Dialogue or rebirth: **Verified**, only 49 BUILDINGs list `sounds`; below). A reference's three values are read as integers and turned into floats.
- **Own object** (**Verified**, the constructor `FUN_140259a80`): an emitter made without a game object (effects, map features, foliage) gets one of its own and has `needs power` and `efficiency multiplier`
  forced to 0, so it plays by distance alone; only a building's emitter (made with the building's object) keeps them.
- **Range.** Every frame the squared distance from the camera **eye** (the node the listener uses) to the emitter is compared with `cutoff² × 100`, i.e. a range of cutoff × 10 units (500; 3000 for `Sun_Beams`):
  strictly beyond it stops the emitter, otherwise it starts if it is not playing and is allowed (below). Buildings run this from their per-frame update (**Observed**). There is **no cap** on the number playing: the range and Wwise's 256 voices are the only limits.
- **Start and stop.** The first start registers a game object of the emitter's own (counter from `0xFFFFF`; a building's emitter uses the building's object); then `SetSwitch("Emitters", name)`, `SetPosition`
  (zero orientation), `SetRTPCValue("Intensity")` only when `intensity × 100` is not 0, and `Start_Emitter` (Play/3, 500 ms fade); a stop is `Stop_Emitter` (Stop/3, 1 s). Destroying an emitter posts the stop and then
  stops everything on its object and unregisters it. With a base intensity of 0 the parameter is never sent for the object, so Wwise reads the **global** `Intensity` (the wind's, set by the weather) until a machine sets
  its own (**Observed**, from the code paths).
- **Power.** An emitter starts unpowered. One that has `needs power` waits for `FUN_140258c20(efficiency, powered)`; it also sets `Intensity` = efficiency × `efficiency multiplier` × 100 + `intensity` × 100 when the value changed,
  for an emitter in range. An emitter without `needs power` starts by distance alone. Only two places call it (**Verified**, the callers of `FUN_140258c20`; nothing else starts or stops an emitter but the distance update and the teardown):
  - **Each frame**, `ProductionBuilding::vfunc_28` (the class of mines, wells, refineries, generators, batteries, wind generators, rain collectors and furnaces; skipped while the game is paused, `DAT_1421349c9` = GameWorld `+0x8b9`, [game-loop](game/game-loop.md#speed-and-pause)):
    efficiency = the building's slot 110, powered = `FUN_140299370` (has power) and efficiency above 0.
  - **Once**, `FarmBuilding::vfunc_72` (finishing construction, and `Zones_BuildBuilding` for a building with nothing left to build): powered, efficiency = slot 108, only if the emitter exists and the building is not yet marked complete.
    `FarmBuilding`, `CraftingBuilding` (the Medical Workbenches, Robotics and Skeleton Limb benches) and `ResearchBuilding` override `vfunc_28` without the call, as do other classes (the Peeler Machine), so their emitters are never told again.
    At that moment nobody works them (efficiency 0), so the `Intensity` stays the base (0 is never sent, so the object hears the global wind `Intensity`) and the emitter plays whether or not the bench is used.
    **Observed**: the order of `read_building_n3` (makes the emitter, only for a complete state) and this call is not traced for a building the player finishes; if the emitter comes second it is never powered.
- **Efficiency** (the chain **Verified**, its meaning **Observed**): `FarmBuilding::vfunc_110` calls slot 108 for every class except `WindGeneratorBuilding`, which returns its turbine's animation value (`FUN_1404cbd90`).
  Slot 108 = operators ÷ raw `max operators` (1 when that is 0) × slot 109 (health × granted ÷ demand of slot 163, 1 with no demand) × slot 119 (the yield `FarmBuilding::vfunc_92` × the BUILDING's raw `output rate` (`+0x1a8`, not the
  `+0x1a4` one that includes `production mult`) × the research production multiplier). Nothing caps it (a drill with `output rate` 1.4 gives 140), so Wwise's curve limits it.
  A generator's demand is 0, so its efficiency is health × `output rate` whatever its fuel or switch. A battery's demand is its rate while its charge is below capacity (efficiency = granted ÷ rate, negative while it drains), else 0.
- **Has power** (`FUN_140299370`, **Verified** from the decompile): true for a pure generator (output above 0, no capacity) whatever its fuel or `power on` (**a generator with no fuel or switched off still hums**); true for a machine
  drawing nothing (output plus research increase 0: wells, looms, silos, furnaces); else false when `power on` is off; else true if the town's generator output (`Town::vfunc_87`'s `+0x474`) is above 0, or the machine
  `gets battery`, the town is in battery mode (`+0x470`) and its batteries' output (`+0x480`) is above 0; no town: true. It is town-wide, not the machine's own grant (a starved machine is powered, with a low efficiency).
- **Data** (probe of the base game, Newwworld and rebirth). Needs-power records with `intensity` / `efficiency multiplier`: `Auto_Mine`, `Electronics_Bench`, `Leather_Tanning`, `Loom`, `Medical_Bench`, `Research_bench`, `Robotics_Bench`,
  `Rum_Still`, `Water_Well`, `Windmill_Large`, `Windmill_Small` 0 / 1; `Stone_Processor` 0 / 0.75; `Generator`, `BioFuel`, `Furnace`, `Silo_Grind` 0 / 0 (they never send `Intensity`: the global one applies); `Battery_Bank` and `Light_Hum` 1 / 0
  (constant 100). `Leather_Tanning` and `Light_Hum` are not the first `sounds` entry of any BUILDING.
- **Buildings.** The loader (`FUN_14029e0c0`) flags a building whose `sounds` list is not empty; when the building is built into the world (`Zones_BuildBuilding`, and again at completion) the flag registers its
  Wwise object (also used by door sounds) and makes **one** emitter from the **first** `sounds` entry only (a Peeler Machine lists Generator and Grind; only Generator sounds), if the building is complete (the first
  byte of its state struct is `is complete`) and `chance` > `rand()` (rolled once). Position = the building's position + its orientation × (the entry's values × the building's `scale`) (the Wind Generator's (0, 240, 0)
  lifts it onto the rotor). Torn down with the building (`FUN_140549920`).
- **Effects** (`EffectHandler::vfunc_1` = `uses_sound` `140102870`, `vfunc_2` `140100a50`, `FUN_140258120`, `EffectHandlerWandering::vfunc_1`). The handlers that make one are the base handler's (point, wandering, global-point effects; the camera and global
  handlers override the update and make none). On its first update after being activated a handler creates its particle system and, from the **first** `sound` entry of its EFFECT, an emitter at its position: no chance roll, no game object of a building
  (an object of its own from the counter, registered at the first start), `needs power` and `efficiency multiplier` forced to 0, base `intensity` kept. Every frame `vfunc_2` copies the handler's position into the emitter (and calls `SetPosition` once registered),
  then runs the range test above, so a wandering beam's sound moves with it. The emitter ends (`Stop_Emitter`, `StopAll`, unregister) with the handler's particle system: after the handler's life is over, its fade-out has run (`FUN_1400f8d10` at 1 or more) and no particle
  of the system is left alive. Base data: EFFECT `SkyBeam` and `venge beam` (type 9, WANDERING_GAS) and `beam1` (type 3, WANDERING) have `Sun_Beams` (AMBIENT_SOUND `Inferno`: cutoff 300, so range 3000; `intensity` 1, so `Intensity` 100 is sent); no other EFFECT has a `sound`.
- **Races** (`uses_ambient_sound` `140629940`, `FUN_1405cfd90`). A character's emitter is made from the **first** `ambient sound` of its RACE on the character's own Wwise object (shared: the emitter registers and unregisters nothing), for a living character only (the corpse
  flag `+0x5bc` clear); every call of `uses_ambient_sound` destroys the old emitter and makes a new one. `FUN_1405cfd90` (the character's frame update) copies the character's position into the emitter (no
  `SetPosition`: the character's object is placed right after) and runs the range test. Base data: the two robot spiders (`Robot Spider Worker`, `Robot Guard Spider`) have `Iron_Spider` (cutoff 50, range 500; `intensity` 0, so the object hears the global `Intensity`).
  A corpse gets a sound too (**Observed**, `CharacterHuman::vfunc_29` `1405ccd90`): AMBIENT_SOUND `Corpse Flies` (`95425-sfx.mod`, emitter `Corpse_Flies`, cutoff 50, `intensity` 1) and the `Fly-Particle` effect (`55393-Newwworld.mod`), made once the body has lain more than 4 of the game's time units
  (`FUN_14066cc00`, hours) in an active zone and removed with the effect; **not done in Meitou**.
- **Meitou** (`WorldEmitters`, `BuildingEmitters`, `WorldObjects.Emitters`; `WorldAudio`). Every emitter gets its own object (ids from 2³²) and the same rules; the roll is a stable hash of the placement (the exe
  uses `rand()`); the level's buildings with a destroyed or incomplete state get none, a player-built building gets its emitter when its site is complete. A town house that has become a ruin since has none, a bought one none for its interior furniture, and one that stands again those of its layouts then (`WorldAudio.UpdateHouseEmitters`). The level's emitters are read once for the whole world
  (a worker task, about 0.2 s) and culled by distance, where the exe makes and tears them down with the zone. They also cover the furniture of each building's interior and exterior layout (`WorldObjects.Emitters`
  mirrors the placement of `Lay`; **Observed**: the exe's furniture path was not traced, layout objects are ordinary BUILDING records with `sounds`). The base level then has 1,252 emitters: 534 from buildings and
  718 from layout furniture. 585 play by distance: 333 `Fire` (campfires, torch posts, streetlights), 157 `Oven` (bread ovens, cooking stoves) and 95 `Water_Tank`. 667 need power (265 `Generator`, 96 `Windmill_Large`,
  94 `Battery_Bank`, 44 `Water_Well`, 36 `Electronics_Bench`, 32 `Research_bench`, 28 `Windmill_Small`, 17 `Auto_Mine`, 14 `Medical_Bench`, 14 `Stone_Processor`, 12 `BioFuel`, 8 `Rum_Still`, 4 `Silo_Grind`, 3 `Furnace`)
  and are driven as [below](#machine-sounds-meitou). Rendered: `Fire` at `Intensity` 10 is −58, −66, −81 dBFS and silent at 50, 200, 400 and 600 units from the listener
  (**Observed**); in the game, with the sound eye moved 84 units from two campfires both started and at 904 units both stopped (a temporary log line).
  **Effects** (`EffectRecord.Sound`, `WorldAudio`): each live effect unit of a group whose EFFECT has a `sound` (the weather's and the placers' groups) gets an emitter `effect/N` at the unit's position, moved to it each frame (`WorldEmitters.Move`) and
  removed when the unit is done. The sky beams (`beam1` in the weather, `SkyBeam`, `venge beam`) therefore play `Sun_Beams` within 3000 units. **Robot spiders** (`CharacterSounds`, `CharacterSoundProfile.Ambient`): the profile's race `ambient sound` starts when a
  living character is within its range of the eye (the character's own object, the current position) and stops when it is out of range or down; the call frequency of `uses_ambient_sound` being Unknown, the emitter is simply kept as long as the rule holds. Corpse flies: an emitter per corpse with flies (`CorpseFlies`); none while the Audio settings' Mute corpse flies (`UserConfig.MuteCorpseFlies`, Meitou only, default off) is on, which also removes those already playing. Quiet corpse flies (`QuietCorpseFlies`, Meitou only, default off) scales the record's `cutoff` by Corpse flies range (`CorpseFlyRange`, 10–200 %; 30 %, 150 units, is Meitou's choice, not a value from the Immersive Flies mod); a changed range makes the emitters again.
- **Map features** (**Verified**, `MapFeature` class: make `FUN_14039c070`, update `FUN_140399510` / `FUN_1403995f0`, teardown `FUN_140399470`). When a placed feature's zone is set up (`FUN_140a0e570`) and it has no
  emitters yet, **every** entry of its MAP_FEATURES `sounds` is rolled by its own `chance` (`rand()`) and makes an emitter at the feature's position + (its orientation × the entry's values) scaled per axis by the
  feature's scale (`+0xe8`, the node's `setScale`); the `hidden` flag is not looked at. The zone's update (`FUN_140a0f010`, `FUN_140a0f2d0`) runs their range test and the zone's feature teardown (`FUN_140399850`)
  ends them (**Observed**: called per frame and on unload, the callers' callers not traced). **Meitou** (`BuildingEmitters.ForFeature`,
  `WorldObjects.Emitters`): read once with the level's buildings (key: the feature's zone, place and entry index; the roll a stable hash), culled by distance.
- **Foliage** (**Verified**, the instance placement `FUN_1406d2410` by disassembly, the cell update `FUN_1406cc470`). After an instance is added to its foliage cell, and only while the cell holds fewer than 100
  emitters, the **first** entry of the FOLIAGE_MESH's `sounds` is rolled by its `chance` and makes an emitter at the instance's position + the entry's values (no rotation, no scale). The child meshes the
  placement scatters round an instance go through the same function. The cell update runs the range test of its emitters and the cell's teardown (`FUN_1406cca00`) ends them (**Observed**: per frame and
  on unload, from the callee lists). The cell is **one zone's** foliage object (**Verified**: `FUN_1406d3e30` constructs it, with the zone at `+0x80`
  whose coordinates seed the layers, and places every layer of the zone into it; the zone loader `FUN_1409ffad0` builds one per loaded zone at
  `+0x100`; the emitter list is its `lektor<SoundEmitter*>` at `+0xe8`, count `+0xf0`). So the cap is 100 emitters per zone across all its layers, in
  placement order: an instance is added, then its emitter is rolled, then its children are placed. The roll is the C runtime's `rand()`
  (`FUN_1409b1c10`), not the placement's generator, and the point is the instance's unsnapped one (TreeLoader3D snaps its own copy; the add
  `FUN_1406d2050` / `FUN_140a46460` only copies it). No base-game, Newwworld, Dialogue or rebirth FOLIAGE_MESH lists `sounds` (above): only mods.
  **Meitou** (`FoliageLayout.Place` fills `FoliageZone.Emitters` right after each instance, `FoliageLayout.MaxEmitters` 100, only for a complete
  placement; `FoliageMesh.Sound`; `FoliageEmitters`, `WorldAudio`): the zones within the farthest foliage emitter's range of the eye are placed in full on a
  worker (with the live player towns and map patches, re-placing any zone a map patch or player town change reaches) and their emitters added, dropped 1000 units beyond; the roll is a stable hash of the zone and the
  instance's index; nothing runs when no mesh has a sound.

#### Machine sounds (Meitou)

`ProductionSystem` derives, for each machine of the player's buildings, `Efficiency` and `HasPower` every tick (display only, not saved, not hashed); `MachineSnapshot.Sound` is what the host passes to `WorldEmitters.SetPower`
each frame (`GameHost.UpdateEmitters`, key = the building's instance id). **Engine choices** are marked.

- **Per-frame classes** (`MachineData.PowersEmitterEachFrame`: function 1 without a farm, 4, 5, 14, 23, 26, 27): `Sound` = (efficiency, has power and efficiency above 0), computed as the exe's chain above from the sim's values: operators
  ÷ `PowerOperators` (the raw +0x3ac, like its power demand; an automatic machine, 0, counts as 1 and works unattended,
  [production](game/buildings-production.md#production)), × the consumer's granted share (a battery's as above), × `Machine.Yield` × the raw `output rate` (`MachineData.OutputRate`) × the research production multiplier. Health is 1.
  Has power follows `FUN_140299370` with the sim's town grid (generators' output above 0, or batteries while the town is in battery mode) and `power on`. A wind generator's efficiency is its blades' wind share (**Verified**, `WindGeneratorBuilding::getSoundIntensity`;
  [rotating parts](game/buildings-production.md#rotating-parts)). Result: a Generator hums whenever built; a well, mine or still sounds while worked and powered, at `Intensity` 100 × the factors where its record has an `efficiency multiplier` (`Stone_Processor` 0.75 ×).
  A battery bank (constant `Intensity` 100) plays while it is full or charging, not while it drains or is empty.
- **Once-powered classes** (benches, research, farms, others): `Sound` = (0, powered), the exe's completion call: they play from the moment the machine exists, at the base `Intensity` (global when 0). **Engine choice**: the order for
  a building the player finishes is Observed only (above), the sound is given to it as for the level's.
- **The level's buildings** and layout furniture: one the simulation runs as a [town machine](game/buildings-production.md#npc-town-machines) sounds by its machine, as the player's do (`BuildingSync.PlaceOf` finds its emitter), and is off once that machine is gone (its house ruined or bought). For
  every other the host decides once when it adds the emitter (`WorldAudio.LevelPowered`, **engine choice**; the exe runs their classes): needs-power emitters of once-powered classes play as above; generators, wind generators (efficiency their wind share, each frame), battery banks (the town is assumed to produce power) and furnace-like machines needing no operators
  play; machines that need operators or town power (wells, mines, processors, stills, looms, silos, distillers, the Electrical Workbench) stay silent. Level furniture
  that is a bench or generator follows the same rule through its own BUILDING record.
- **Machine volume** (Meitou only). The Audio settings' Machine volume (`AudioSettings.Machine`, 0-100 %, default 100 %: the game's level) scales
  every emitter whose AMBIENT_SOUND has `needs power` or a positive `efficiency multiplier`, dry and sent (`WorldEmitters.MachineGain` through
  `WwisePlayer.SetObjectGain`, Meitou's own per-object gain, no Wwise call). In the base data those are the drills, wells, generators, batteries,
  wind generators, processors, stills, looms, benches, lamp hum and ovens (`95397-sfx.mod`, `needs power` 0 and `efficiency multiplier` 0.6;
  **Verified**, the 27 AMBIENT_SOUND records); effects, map features and foliage have both forced off, and the fires, water tanks, ceiling fan and
  corpse flies have neither set, so they keep their level. It also scales miners' pickaxe swings (`Attack` with `Weapons` = `Work_Pick`) and
  `Impact` events with `Impacts` = `Ore`, `Stone` or `Copper` fired from a working layer (`CharacterSounds.MachineGain` through
  `WwisePlayer.PostWithGain`, per play so footsteps, voices and combat on the character keep their level; at 0 % they are skipped; door bashing and
  dismantling have no work layer and are unaffected).
- **Power switch.** The exe's `FarmBuilding::vfunc_161` (the machine panel's power button) flips `power on`, then sets the `Generator` switch to `On` / `Off` on the GUI object 110 and posts `UI_Generator`
  (**Verified**). Meitou: the building panel's power and battery toggles (`BuildingSelection.SiteAction`, `machine-power` / `machine-battery`) post it the same way before `SetMachinePower`.

### Other world-side events

From the same trace (**Verified**; hashes in [wwise-bnk.md](formats/wwise-bnk.md)). **Doors** register a Wwise object at construction (the door class sets the flag that buildings with `sounds` get) and set `Door_Type` from `door type`
(DoorMaterial 0 Wood, 1 `Mechanical_Metal`, 2 `Gate`). On the door's object: `Door_Open` when it starts to open (state 0 to 2), `Door_Close` when it starts to close (1 to 3), `Door_Shut` when closing ends (3 to 0) **and**
when opening ends (2 to 1), and `Break` for doors and walls whose integrity falls to 0 (`DoorStuff::vfunc_62`, `WallBuilding::vfunc_62`; see **Break** below). Turrets post `Turret_Mvt_Start` / `Turret_Mvt_Stop` (`TurretBuilding::vfunc_28`) and the
gun's shot sounds on the building's object (see **Turrets**). `UI_Generator` (`FarmBuilding::vfunc_161`), the `Building_*` build-mode sounds and `Building_Click` (select sound) belong to the interface.
**Meitou:** door sounds as above (`Meitou.Game.Audio.DoorSounds`, fed each frame by `GameHost.UpdateDoorSounds` from the snapshot's doors, which carry each door's
position, record and broken flag). A door object takes the leaf's centre, else its building's origin. A door missing from the snapshot is closed, since the
snapshot leaves out plainly closed doors. A door seen for the first time is assumed to have been closed (if it is opening) or open (if it is closing); one at rest is taken as it is, so a load is quiet. Doors over 3000 units from the eye are skipped
(**engine choice**; the exe posts for every door). The `--quit-after` log counts the door sounds.

**Break** (**Verified**, `DoorStuff::vfunc_62` `14029d690`, `WallBuilding::vfunc_62` `14029d560`; the damage entry of the building, called through the vtable). Given a hit's two floats (`p0`, `p1`; `p1` is the heavier term): a door that is not already broken takes
`clamp(2·p1 + 0.5·p0, 20, 60)` and loses 0.015 × that of its integrity (wall: half the sum, clamped 10 to 60, 0.003 ×); when the integrity is 0 or less it is marked broken (virtual `+0x310`/`+0x340`) and `Break` posts on the building's object. **Neither
function sets the `Break` switch group** (cases `Door` and `Gate`, bank `SFX_General_Bank`): no other code in the exe sets it (**Verified**, no `SetSwitch` string `Break`), so with the group never set the original plays the container's default, which
is silent (**Observed**, rendered). **Meitou:** `DoorSounds` posts `Break` when a door becomes broken (the lock bash `LockSystem.Bash` and a lockpick's break set `DoorBroken`), after setting `Break` to `Gate` for door type 2 and `Door` otherwise
(**engine choice**: it fixes the exe's omission; Fixes settings page, `Door break sound`, off plays as the exe). Neither break posts `Character_Unlock_Success`. Walls: a wall line hit to 0 (`CombatSystem.StrikeWall`, called by `LockSystem`'s wall smashing) emits `SoundKind.WallBroken`; the host posts `Break` on a pooled object at the wall's position (`CharacterSounds.WallBreak`; the exe uses the
building's object), with `Break` = `Gate` under the same setting (**engine choice**; off: unset, silent as the exe).

**Turrets** (`TurretBuilding::vfunc_28` `140434b70`, `RotatingEnt::vfunc_2`). **Verified:** each frame of an active turret with a target the largest angle its turning parts still have to turn (`FUN_1404cc0d0`, degrees) is kept; with the counter at 0 and that angle over 0.1 it posts `Turret_Mvt_Start` and sets
the counter to 8; the counter counts down every frame and posts `Turret_Mvt_Stop` on reaching 0 (so a turret that keeps turning posts a start and a stop every 8 frames; no fade on either). Both post on the building's object (`+0x208`, registered when the gun first asks for it).
The turning parts are the BUILDING_PART records with `rotation function` 5 (ROTATION_TARGET): in order, each takes the aim point in its own frame and turns by its error (yaw part, `rotation axis` Y: `atan2(x, z)`; pitch part: `atan2(-y, √(x²+z²))`) limited to
± the turning speed × frame time (efficiency × `aim speed` × (1 + 0.01 × damage), [combat](game/combat.md#turrets)). `TurretBuilding::setup`
(`0x14043b9f0`, table `0x141d91598`) reads the `gun turret` GUN_DATA's `shoot sound` (`GunSounds`: 0 `Crossbow`, 1 `Harpoon`, 2 `Crossbow_Turret`,
3 `Harpoon_Turret`, fcs.def default 3) and sets the `Weapons` switch on the building's object to that name; a shot (`FUN_14043a730`) posts `Attack`
on the building's object. **Unknown:** the
idle behaviour of a manned turret without a target. **Meitou:** the simulation fires turrets and publishes who mans which turret and its aim point (`CharacterSnapshot.Turret`, outside the hash).
`TurretAudio` keeps a display-only copy of each manned turret's parts within 4000 units (stretched by the Sound range, [hearing range](#hearing-range)), turned toward that aim point by the rule above in game time at efficiency 1, the turret taken as upright (engine choice: a lean changes only how long the sound runs) (`TurretSounds`, `TurretRig`),
and posts the two events on an object of its own at the turret (a start beyond 3000 units from the eye is dropped; **engine choice**). The gun mesh turns with the simulation's angles ([render-objects](render-objects.md#turrets)). A shot
(`SoundKind.TurretShot`) posts `Attack` with `Weapons` set from the gun's `shoot sound` on a pooled object at the muzzle (**engine choice**);
a GUN_DATA's `meitou shoot sound` and code mods' filters can replace it ([shot sounds](modding.md#shot-sounds)).
To hear it: a town under attack whose guards man their turrets, or a player character sent to a turret with an enemy in range.

### Weather

`Weather_Rain_Start` / `Weather_Rain_End` when the rain level becomes non-zero / zero; `Weather_Wind_Start` when the wind starts. The game
posts `Weather_Wind_Stop` to stop it, which no bank has (the bank's event is `Weather_Wind_End`), so in the game the wind bed never stops
once started (Observed, by the hashes; not heard in the game).

### Volumes

The six sliders become the `User_Volume_*` game parameters × 100. Each category's **bus** in `Init.bnk` turns its parameter into a gain
through a curve: Ambience (`95836E4C`): silent up to 5, half at 65, full at 100, so the default 0.5 plays at gain 0.375 (−8.5 dB). The
other buses are alike (SFX, UI: half at 65; Music: half at 50 and −4 dB bus volume; VO: linear; footsteps +6 dB bus volume, unity at 50 rising to 1.5× at 100).

### Characters: footsteps, combat, voices

Every character is a Wwise game object (the exe numbers them from 1000 in a per-handle map), repositioned with its facing every frame. Events are posted
through one helper (`FUN_1405c9a70(char, event, maxSqDist)`): **dropped when the character is farther from the camera eye than the limit**, squared 1,000,000
(1000 units) for everything, 40,000 (200 units) for footsteps, 0 (never) for stop events. `Movement_Speed` (units per second) is set only within 1000 units; the ground is looked up only within ~346 units
(squared 120,000). All **Verified** (exe decompile) unless marked.

- **Footsteps and swings are animation data.** An ANIMATION, ANIMAL_ANIMATION or COMBAT_TECHNIQUE record lists ANIMATION_EVENT records in `events` (BUILDING_FUNCTIONALITY in
  `animation events`), each reference's first value the time in per cent. The record has `event` (the Wwise event), `override state` / `override value` (a switch set on the
  object first) and `stop` (posted when the animation ends). Only the highest-weight animation that has events fires them (`FUN_1405b5c30`); the cursor (`FUN_140064690`) fires
  the events between the last and the current fraction, the rest of the pass when the clip wraps, and everything up to the fraction at once when an animation becomes the dominant one.
  An event named exactly `Footsteps` with no override first sets `Armor_Worn` to the body armour's `material type` (Cloth, Leather, Chain, Plate; the heaviest body-slot item, `FUN_1405d28b0`).
- **Surface** (`CharMovement::vfunc_11` calls `FUN_14065df80` while a character moves; `FUN_1405cafc0` sets the switch, `FUN_140a08c70` names it). **Verified** unless marked. GroundType 0..8 names Sand, Grass,
  Concrete, Wood, Metal, Water, Mud, Snow, Dirt; a RACE with `barefoot` and no boots uses `BFoot_Sand`, `BFoot_Grass`, `BFoot_Wood`, `BFoot_Metal`, `BFoot_Dirt` for those (the rest are shared). The name table has no bound:
  a type past 8 reads beyond it. The base game has 9 in the BUILDING `Bridgehead` (`interior material`) and in seven layers of five BIOMES records: the Ashlands' ground, dirt and road,
  Artery's slope, Blister's dirt, the grass of Canyonlands Crater and Tarsands. Neither the exe, the editor's enum nor the banks' `Surface_Material` switch names it. In order:
  1. Height under 100: `Water`.
  2. The ground ray (`FUN_14065f160`, run for the movement: from 20 units above the character straight down) leaves the hit's collision group and the hit object's handle on the movement. Its masks are `0x7de04` (groups 2,
     9..12, 14, 15..18) when the character is in no building and `0x7f9e00` (groups 9..12, 15..22; no terrain or foliage) when it is in one. The terrain can override a lower hit (**Observed**; gated by a character flag at `+0x1a9` and, in a building, a building property via vfunc `0x330`; not decoded). Group 2 (the terrain,
     **Observed**): the BIOMES record under the point (biome map pixel, five bytes: ground, slope, grass, dirt, road type) picks by the overlay map's channels at that point (A above `0xA0` road, B dirt, G or R grass, else
     ground), only within ~346 units of the camera (squared 120,000).
  3. Any other group: when the hit object is a BUILDING (handle type 0; any other object, such as a foliage one, leaves the switch as it was), the building's `exterior material` (`FUN_14029e0c0` reads both fields into
     the building, `+0x220`) when the character is in no building (its place handle, `CharacterAnimal::vfunc_59`, is the null handle, type `0xb`), else its `interior material` (`+0x21c`). Both are GroundType BUILDING
     fields (fcs.def defaults: interior Wood, exterior Concrete) and belong to the whole building, not to the part hit. No distance limit on this branch.
  Base game, all 603 BUILDINGs set both (interior/exterior): Wood/Concrete 412, Metal/Metal 131, Wood/Wood 21, Mud/Metal 13, Wood/Metal 6, Concrete/Concrete 6, Dirt/Mud 5 (hive), Water/Metal 2, Dirt/Dirt 3, Metal/Concrete 1,
  and three odd ones (Sand inside: `Carpet`, `Weird Crate`; 9 inside: `Bridgehead`). The 58 with an indoor hull: Wood/Concrete 36, Metal/Metal 12, Concrete/Concrete 6, Dirt/Mud 2, Metal/Concrete 1, Wood/Wood 1.
- **Weapons switch** (set on the object when it equips; table indexed by WEAPON `skill category`): Katanas, Sabres, Blunt, Heavy, Hackers, (unarmed: none), Bow, Turret, Blunt. The bank's values are `Katanas`,
  `Sabres`, `Hackers`, `Heavy_Weapons` and so on, so **Observed (names compared, not heard):** the exe's `Blunt`, `Heavy`, `Bow` select nothing and those weapons' swings are silent in the original; Meitou keeps that.
  Animals set `Weapons` to their creature name and `Creature_VO` to it too.
- **Impacts** (`Impact` event on the defender, after setting `Impacts`): a blow that lands: `Light_Hit` or `Heavy_Hit` (heavy = it staggers), `HtH_Impacts` or `HtH_Impacts_Robot` when the attacker fights
  unarmed (robot race); blocked: `Parry` (`HtH_Impacts` for an unarmed non-robot attacker), nothing when the block is a dodge technique (the base game's `Dodge back` rows are flagged
  `is block` and `is dodge`; **Verified**: the outcome test `FUN_140665fa0` checks `is dodge` (+0x2d) first and returns 0, a dodge, before it looks at `is block`, and take-hit `FUN_1404394f0` posts nothing for 0); dodged: nothing; a bolt into a body: `Deflection` after `Armor_Worn` when armour covers the spot, else `Impact`. A bolt in the ground:
  `Impact` on a pooled object at the spot, `Impacts` = the ground's name (Stone for anything unnamed). `Attack` on a shooter.
  **Meitou:** a CROSSBOW's `meitou shoot sound` and code mods' filters can replace a shot's sound ([shot sounds](modding.md#shot-sounds)).
  **Where they are made:** single player and the listen server's own seat take Hit, Blocked and Down from the simulation. A replica receives Blocked from the
  server and derives Hit and Down from animation layers and body state ([replication](replication.md#derived-effects-replica)).
- **Voices** (`VO_Bank`, loaded explicitly). A person's `VO_Races` = RACE `sounds` (0..3: Human, Shek, Hive, Robot; other: Human) plus `_Male` / `_Female` unless single-gender; an animal's `Creature_VO` = RACE
  `sounds` less 4 indexing Beak, Bull, Cage, Dog, Duck, Gar, Goat, Gorillo, IronSpider, Leviathan, Pack, Spider, Turtle (below 4: Dog). A landed hit: **50 %** (`random & 8`) `VO_Get_Hit` (animals `VO_Creature_Take_Damage`).
  Animals only: `VO_Creature_Die` when they go down, `VO_Creature_Victory` for a melee striker whose blow beat the victim's whole squad (`FUN_1404394f0`, [squad defeat](game/factions-squads-towns.md), **Verified**), `VO_Creature_Alert` when a sense pass finds a threat to the animal or its faction where the pass before left none ([senses](game/perception.md#senses), **Verified** `FUN_14085a070`; not tied to a fight's start), `VO_Creature_Passive` on a 20 to 60 s timer (the first up to 100 s; **Verified** `FUN_1405cdf00`: nothing while the animal is down and the timer stays due; in combat mode the call is skipped but the timer still reschedules; none while the game is paused, whose frames skip the character loop `FUN_140786e30`, `FUN_140788a00`, so one that came due then plays at the unpause). People have no
  other voice events in the exe's character code (grunts on swings are inside the attack events' containers).
- **Character tasks** (all through the same helper unless noted; slots 1 / 2 / 3 of a task are start / update / end): `Character_Build_Loop_Start` and `_Stop` (Build 2, Repair 95), `Character_Medic_Start` / `_Stop` (First aid),
  `Character_Unlock` (loop, 1000 units; started by Task_UnlockDoor, Task_PickLock (also for shackles) and Task_CutShackles (also locks) at their start; Task_BruteForceShackles starts none) stopped by `Character_Unlock_Success` (slot 2 when a roll, cut or
  break works; a click that holds the Stop) and `Character_Unlock_Fail` (a bare Stop, slot 3 of Task_PickLock and Task_UnlockDoor, so at every end of the task, success included;
  all **Verified**: strings, callers and the bank's actions), `Character_Lock` (Task_LockDoor), `Character_Bed` with `Bed` = `Get_In` / `Get_Out`,
  `Character_Pick_Up_Ground` (`Task_Pickup` slot 2, 1000 units, after the `Inventory_Items` switch, which the bank ignores; posted when any of the stack went into the inventory, not when nothing fitted; **Verified**, `SFX_General_Bank`: plays `Sound 052E6AF6` (the same object as `Inventory_Open`) and `Sound 0277F14F` 80 ms later, both under the 2D UI `ActorMixer 3D2A6A2F`, `pos C3`, with no 3D attenuation), `Character_Pick_Up_Person` / `Character_Drop_Person` (on the carried person, with its `Armor_Worn`), `Character_Loot` (character target) / `Character_Inspect`,
  `Character_Consume` with `Consume` = `Eat` (200 units) and `Sell_Item` (200 units). `Character_Building_Materials` (`Task_AddMaterialsToBuilding` slot 1 `FUN_140351e20`,
  1000 units) is posted but **no bank has it** (**Verified**: its hash `4537CE1A` is no event of any of the install's 24 banks, `meitou-tools audio <bank>`), so it is silent. Involuntary drops (knock-out, ragdoll) are silent.
  `Sell_Item` and `Character_Inspect` set no switch first (neither poster calls the switch helper) and read none: each is one plain Sound in `SFX_General_Bank`
  (**Verified**, dumped), so they play whatever the object's switches are (**Observed**, `audio render`: about −56 and −45 dBFS RMS in their first second).
  `Character_Drop_Ground`, `Taunt` and `Create_Character` are posted on the GUI object ([Interface](#interface)).
- **Machine work** (**Verified**, decompile): each update of `Task_OperateMachine` (slot 2 `FUN_14035bc90`, once `tryOperate` passes and the clip, the functionality's `animation` else
  `stonemine`, plays) and of `Task_UseTrainingDummy` (slot 2 `FUN_14035c1e0`) adds the BUILDING_FUNCTIONALITY's `animation events` to that clip on the operator (`FUN_140065280`, `FUN_140064e10`;
  time = value x 0.01): a sorted insert that skips an event record already there at that time and moves the clip's next-event index past an event inserted before its last fraction
  (`FUN_140064870`). No removal was found: they last as long as the clip's instance (**Observed**). Data (base game and rebirth, **Verified** by probe): mines `Impact` with `Impacts` =
  `Ore` / `Stone` / `Copper` at 30 %, plates and weapon smiths `Plate` 30 %, farms `Character_farm` 30 % (with a ground effect, below), sword and assassin training `Dummy` 40 %;
  the `stonemine` clip's own `Pickaxe` is `Attack` with `Weapons` = `Work_Pick` at 10 %. SFX_General_Bank has those `Impacts` cases and `Attack`'s `Work_Pick` (**Verified**, hashed names).
  The AI's worker goals act out through the same task (87 / 221, [ai-tasks](game/ai-tasks.md#slave-work-shout-and-capture)), so NPC town workers and obedient slaves sound alike.
- **Ground effect** (a particle, not a sound; **Verified**, decompile, unless marked): an ANIMATION_EVENT with `ground effect` set also becomes an `AnimationGroundEvent` on the clip
  (`FUN_140064e10`; it keeps the `bone`). Base game and rebirth (**Verified**, probe): `Footstep R` / `Footstep L` (bones `Bip01 R/L Foot`) and the farms' `Impact Farm` (no bone).
  Firing (`FUN_140065330`): nothing while a character flag at `+0x1a9` is clear or without a body entity (**Observed**). The point is the named bone's world position (the character's
  without a bone or when the bone's height comes out 0). Ground events share the clip's event list and cursor with the sounds (`FUN_140064690` calls each event's own fire), so only the
  dominant clip fires them. Under the water height (the depth is the water height less the point's height, so the ankle bone, not the sole): the BIOMES record's `water effects` entry
  (v0 depth, v1 speed) with the greatest v0 at most the depth, then greatest v1 at most the speed, at the water surface, no turn; the biome is the one under the point (`FUN_140a0ac00`,
  the footsteps' lookup), else the record `EMPTY`; none when no entry fits. Dry (the point above the water height): only when the ground ray's hit has the null handle (the
  movement's `+0x340` hit handle type `0xb`: the terrain, not a building floor or foliage; the field `FUN_14065df80` reads for the footsteps' building branch); the biome's
  `ground effects` slot for the overlay channel at the point (`FUN_140a16f70`, the footsteps' channel pick: `FUN_140a16c90`, A above `0xA0` 4, B 3, G 2, R 2, else 0; nothing while the
  tile loads), fired when the speed (character vfunc `0x48`: the movement's speed at `+0xb8`, 0 for a character that is down or dead) is at least its min speed and `rand()`/32768 is at
  most its chance; a bone puts the point on the terrain (the height at the bone's X/Z), no bone leaves the character's position. Slots (biome loader `FUN_140a13750`): an entry's v0
  above 2 is lowered by one, then 0..4 picks the slot, a later entry for a slot replaces an earlier one; v1 is the min speed, v2 x 0.01 the chance. The effect spawns only inside the
  camera frustum widened by 100 units (`FUN_140a08c00`, `FUN_1406ae7b0`, the constant at `DAT_141683250`), through a pool of 100 instances (the world's constructor `FUN_140a0ccd0`;
  none spawns when it is full) that retires an instance when its particle system has stopped or it is 10 s old (`FUN_14040be00`, the float at `DAT_14167fad4`); the instance stands at
  the point with no turn. Data (`gamedata.base` dump, **Verified** by probe): 59 BIOMES list `ground effects`, four entries each: EFFECT records `Dustkick01`, `01a`, `01b`, `01c`,
  which all name the one particle system `Dustkick01`; v0 0..5, min speed 0, 4, 30, 40 or 130 (mostly 40 or 30, running; 0 kicks for a standing farmer too), chance always 100; slot
  1 is never read (no overlay pixel gives channel 1). 70 list `water effects` (`Watersplash` v0 0, `WadingFoam` v0 3; v1 0); a farmer standing at work (speed 0) kicks dust only
  where the slot's min speed is 0 (**Observed**). The EFFECT records (**Verified**, probe of the user's load order): `Watersplash` is system `Footsplashes01` (three one-particle
  crowns, 7 to 14 units, standing on the surface, gone in 0.2 to 0.5 s), `WadingFoam` is `WadingFoam` (flat foam on the water: a base for 1 s, splashes for 0.8 to 2 s, a residue
  for 11 s that wanders 0.4 units a tenth of a second and turns; each emitter is forced, one burst at its start, the 0.4 to 2.5 s `duration` only ends it). So a foot whose ankle bone
  stays above the water (ankle-deep water) shows no water effect; it takes the dry half.
  **Meitou** (`GroundSplashes`): the water half, as above, on the snapshot's dominant layer with the sounds' cursor; the system is fired with `ParticleRenderer.Burst` for 3 s
  (its emitters stop at their own `duration`); the speed is the shown snapshots' horizontal distance over the ticks between them. The dry half is `Effects.DryGroundEffects`: the
  biome's slots, a character on a building floor refused (`CharacterAudio.FloorSurface`, the null-handle test), the 100-instance pool kept by counting kicks for 10 s of the frame
  clock, `Dustkick01` fired with `Burst` for 0.25 s (its emitters are forced). With `contactfoam` a foot over wet ground takes the shallow splash instead of dust. A machine's ground
  events (the farms' `Impact Farm`, no bone, speed 0) ride on the operator's clip as its sounds do; only a biome slot with min speed 0 kicks dust for a farmer (**Verified**:
  `FUN_140065330` reads the biome only). Debug: `ground-at`, `dust-stats` ([agent-playtest](agent-playtest.md)). **Observed** (a runner on sand): a faint cloud
  behind each step, 9 kicks in about a second of running.

Meitou (`CharacterSounds`, `AnimationSoundEvents`, `GroundSurfaces` in `Meitou.Game.Audio`; `CharacterAudio`): characters within 1100 units of the eye get an object (dropped past 1400, or when they leave the snapshot);
the host hands each character's place, facing, speed (horizontal distance between the last two snapshots over the tick) and animation layers (`AnimationLayer.Length` and `.Definition`, added to the snapshot) every frame.
Combat facts come from `World.Sounds`, a display-only queue the host sets while audio runs (blocks, hits, shots, bolt hits and sticks, characters going down, fighters taking up a fight); nothing in the simulation reads it, so
it is outside the state hash. Overlay tiles for the ground load on a worker (6 kept).

Building floors in Meitou (`BuildingFloors` in `Meitou.Game.Rendering.Objects`, `FloorSurfaces.HighestBelow`, `CharacterSounds.Floor`, `CharacterAudio`; display only, nothing reaches the simulation). For a moving character within the
surface limit (120,000 squared; the exe has none for buildings, but footsteps sound only within 200 units), asked again after it moved a unit: the placed BUILDINGs (ruins on their `destroyed collision`, as the exe hits them) of the zones within 400 units (X/Z of the building's
position) are listed on a worker; a building's floor collision (`FloorSurfaces.For`: ordinary and stairs parts, groups 9..12 and 15..18) is made on a worker when a character first comes within 400 units. The highest upward-facing
floor triangle under the feet and at most 20 above them is the hit, taken when within 4 units below the feet (engine choice: the sim stands on the navigation mesh); the highest across buildings wins. The character is "in a
building" when the renderer's indoor hull test (`InteriorAt`, margin 2) holds, else outdoors. A hit gives the building's `interior material` or `exterior material`; no hit, or the floors not made yet, leaves the terrain overlay
(and a material past 8 changes nothing). Differences from the exe (**Observed**, engine choices): the terrain override above is not implemented (a floor slab at or just below the terrain, within the 4 units, gives the building's material where the exe may say terrain); buildings under construction count as finished (the exe shifts their parts to the passable groups until built); furniture (groups 19..22, in the indoor mask) is not
a floor, and terrain showing through holes in an indoor floor falls to the overlay (the exe's indoor ray has no terrain bit); walkable foliage outdoors uses the overlay (the exe leaves the switch unchanged); a building
whose floor lies farther than 400 units from its position is missed at that distance; the first steps near a building not yet loaded use the overlay.

Task sounds in Meitou (`CharacterLoop`, `CharacterSounds.Job` / `.Carried`; `CharacterAudio`). The snapshot carries the movement task, whether a lock is being picked and whether the character is in a bed (read-only, outside the hash):
`Task.Build` at work on its site (`Engineering`: its job used the skill this tick; not on the walk there or a fetch, as row 2 Building needs `isAtLocation`, **Verified**, the TaskData row) is the `Character_Build_Loop_Start` / `_Stop` loop, `Task.Treat` the `Character_Medic_*` loop, a lock being picked or shackles being picked or cut (`WorkingShackles`; not while walking to it) the `Character_Unlock` loop (a change of job stops the old loop first, with `Character_Unlock_Fail`, the exe's bare Stop; a character that gets its object mid-job starts it
then; **engine choice**: an interrupted cut is stopped too). Breaking shackles has no loop, as in the exe. One-shots: `Character_Loot` when `Task.Loot` starts; `Character_Bed` (`Bed` = `Get_In` / `Get_Out`) when the bed state changes; `Character_Pick_Up_Person` when a body is lifted and `Character_Drop_Person` when a put-down order sets it down (both on the carried person, with
its `Armor_Worn`; a drop by knock-out or ragdoll is silent, as in the exe); from `World.Sounds`: `Character_Consume` (`Consume` = `Eat`, 200 units) when `FeedSystem` feeds, `Character_Unlock_Success` when a pick works, a character is freed from shackles (picked, cut or broken) or a warden unlocks a door or cage, `Character_Lock` when a
warden locks one, `Character_Pick_Up_Ground` on a character of the viewer's own faction that takes a ground item (all or part of the stack; scoped to the picker's faction in `WorldEventCollector` and `CharacterAudio` because the bank's event is 2D with no attenuation), and, as the sound of `PutShacklesOrder` (the player's stand-in for the exe's drag of shackles onto the target's armour slot, which posts `Item_Drop`
on the GUI object with `Inventory_Items` of the item, `FUN_140715560`), that `Item_Drop` through `UiSounds` when the shackles are on; `TakeOffShacklesOrder` (the stand-in for dragging open shackles out of the slot into the grid) posts the same when they come off (`SoundKind.ShacklesOff`). The exe's AI cuffing (`Task_CuffTarget`: "Restraining" bar, `medic` animation) posts no event (**Verified**: no `PostEvent` caller in it), so a put-on by anyone but the player is silent. The RE found no task sound for dismantling (order 96; only `Task_Build`, orders 2 and 95, loops: **Observed**), so it is silent but for `Thing_Complete` when done.
`Character_Inspect` (**Verified**, `Task_Loot_Order` start `FUN_140354dc0`: `Character_Loot` for a character target, else `Character_Inspect`, 1000 units; containers, storage, furnaces and the
other loot targets of [ui-input](game/ui-input.md) are order 26): on the opener when a container's window opens (`ContainerAccess.ContainerWorkers`, `SoundKind.Inspected`) and when a player storage the
building menu walked the selection to opens (`BuildMode.UpdateStorageOpening`). `Sell_Item` from shoppers (**Verified**, `FUN_1409a14b0`: after a unit is bought, whether or not the buyer keeps it, when the
price is above 0; 200 units on the shopper): it and the price floater are both inside the test of the GUI's shown flag (GUI `+0x330`, `DAT_142133ae0`, flipped by the
hide-interface action `FUN_1406e2a20`; set means shown, **Observed** from its readers), so neither happens while the interface is hidden. `NpcTrade.Buy` queues the floater
(`Floater.Price`) and `SoundKind.NpcBought`; the host posts `Sell_Item` only while `PlayerInterface.UiVisible` (the floater: [ui-screens](game/ui-screens.md#8-damage-floaters)).
`Character_Drop_Person` at the corpse machine (**Verified**, `Task_FeedCorpseIntoMachine` slot 3 `FUN_1403567a0`): the body is destroyed first (`FUN_140799af0`
only puts it in the world's dying map with a 5.0 timer, counted down by the characters' frame time `DAT_142133794` in `FUN_14079d8a0`), then its `Armor_Worn`
is set from the character's cached body armour (`+0x68c`, refreshed by `FUN_1405d28b0` from Character slots 51 and 52, which also redo the worn-gear totals `FUN_140887030`: equip and unequip, **Observed**)
and the sound posts on its object, 1000 units; the deletion 5 game seconds later stops everything on that object and unregisters it (character destructor
`FUN_140622a80`). Meitou: the simulation's event carries the body armour (`World.BodyArmourMaterial`, `SoundEvent.Armour`); `FedBodySounds` gives each body an
object of its own at its last place and ends it after 5 game seconds (real time × speed, 0.01 a frame at speed 0). **No trigger in Meitou:**
`Character_Unlock_Fail` as a sound of its own (it is only the loop's Stop; a failed roll posts nothing, as in the exe), `Character_Building_Materials` (no bank has it).
Meitou's wardens have no unlock loop (their rounds only start the click); the player's lock picking loops as the exe's `Task_PickLock`.
Machine work: while an operator works (the player's operate task, or an AI worker's or obedient slave's standing work at its building's functionality clip: `CharacterCold.ActionWork`),
the snapshot's `WorkEvents` (functionality and clip) has the host give that clip's layer its events with the functionality's added (`AnimationSoundEvents.Attach`), kept until the layer
is gone; a clip still playing when its worker starts at another machine takes that machine's events too, as the exe's instance would. The town's training dummies and the
home's workstations are pretend-operated by 43 / 275 through 221, the same `Task_OperateMachine` (**Verified**, `FUN_14035bc90`: no exception for function 7 but the XP),
so their sitters play the functionality's clip with its events (the dummies' `Dummy` impacts): `AiSystem.PretendOperate` sets `ActionWork` too. The simulation's time of a looping clip that is neither synched nor a side step runs on past its length; the host wraps
its fraction, so the events of `stonemine`, `chop down static` and the swim clips fire on every pass, as the exe's cursor does.

**Unarmed `Weapons`** (`FUN_1402b4570`, when a technique is chosen): the switch becomes `HtH_Punch` when the technique's last blow uses limb 0 or 1 (the arms, **Verified**) else `HtH_Kick`, with `_Robot` appended for a robot (**Observed**: the exe also appends it when a limb check on the attacker's race says robotic limbs). Meitou applies it when the animation of a COMBAT_TECHNIQUE valid
for unarmed fighting only (not a block or dodge, not a creature's) starts (**Observed**: the exe's guard on the technique is a flag whose meaning is not traced).

### Interface

Every interface sound is an event on the **GUI object, 110**, posted by the handler of its own widget; the exe has no central click hook (**Verified**: all 142 `PostEvent` callers, handler addresses in the table are
the exe's). Posts are unconditional unless noted. Events that are not in `SFX_General_Bank` (so silent): `Medic`, `Initiate_Conversation`, `gui_notrade`, `gui_noequip`.

| Event (switch) | When |
|---|---|
| `Hover` | the pointer enters one of the seven title buttons (**Observed**: the binder is probably mouse-set-focus) |
| `General_Click` | title and Esc-menu buttons, new-game, load/save, options and message-box buttons, save-list rows, inventory Arrange, Jobs toggle, run-speed arrows, job Remove, a portrait click that selects, character-editor arrows and buttons; Sneak turned **off** |
| `Create_or_Load_Game` | a load or new game starts (music director) |
| `Game_Speed_Normal` / `_x2` / `_x4` (state `Game_Speed`) | the HUD speed buttons (the exe also on F2 to F4); speeds 1, 2 and 5 only |
| `Change_Level` | the floor arrows (the PgUp/PgDn keys are silent) |
| `Stats_Preview` (`Stats_Up` opening, `Stats_Down` closing) | the extended-stats button |
| `Blocks_Only` / `Stealth` (on) / `Taunt` | the Block, Hold, Passive, Ranged orders (on and off) / Sneak on / Taunt |
| `Right_Click` | an order given: right click, context menu or quick order; not a move order while steering |
| `Permanent_Job` | an order given with Shift (a job added to each selected character's list instead of a one-shot order), once per order however many characters get it and even if the add is refused: `FUN_1407f5a90` posts it unconditionally after its loop over the selection (**Verified**, decompiled; the dispatcher link is **Observed**, [ai-tasks](game/ai-tasks.md)); Medic and Rescue with Shift the same; its hash is in `SFX_General_Bank` (**Observed**) |
| `Inventory_Open` / `_Close` | any inventory window (character, bag, loot, trade) created or removed |
| `Item_Lift`, `Item_Drop`, `Sell_Item`, `Character_Drop_Ground` (`Inventory_Items`) | an item picked up with the mouse / put down / traded / dragged out to the ground; the switch is by record, below |
| `Stats_Open` / `_Close`; `Tab`; `Map_Open` / `_Close`; `Tech_Open` / `_Close` | windows: stats; overview tabs (map 0, research 2; the others `Tab`); Map_Close only when closing on the map tab |
| `Building_Button`; `_Navigate`; `_Confirm`; `_Undo`; `_Place` (`Building_Place` = `Outdoors` / `Indoors`); `_Cant_Build_There`; `_Click` (`Buildings_Click`) | entering build mode; list and arrow selection; confirm; undo (only with something queued); a placed ghost; a refused one; selecting a building (index 0 is silent) |
| `UI_Generator` (`Generator` = `On` / `Off`); `Building_Lock_Unlock` (`Build_Lock` = the state being *left*) | machine power switch; door Security button (`FUN_140547060` sets `Build_Lock` to `Lock_Building` when the door's lock flag is set, else `Unlock_Building`, posts, then flips the flag: **Verified**, decompiled) |
| `Dialogue_Choice` (`Dialogue_Choice` = `Continue_Conversation`) | a reply picked |
| `Notifications` (`Notifications` = `Building_Complete`, `Thing_Complete`, `Bounty_Fulfilled`, `New_Biome`) | construction finished; research or blueprint learned, a dismantle finished; a bounty paid; the HUD biome banner appearing ([Biome banner](game/ui-screens.md#biome-banner), `MainBarGUI::vfunc_10`, **Verified**). Meitou's own: `Thing_Complete` also rings a multiplayer chat ping ([Chat](replication.md#chat), **Observed**), an offer banner and a trade another player opens with you |
| `Slider`, `Create_Character` | a mouse button (any) going down on a data panel's editable slider (`DataPanelLine_SliderEditable`: `FUN_1406f8c60` binds `FUN_1406f65a0` to its bar's pressed event, widget `+0x118`; MyGUI's ScrollBar re-raises a press on its arrows, track and thumb as its own, **Observed** from MyGUI 3.2.2's `ScrollBar::notifyMousePressed`): the new game's advanced options, the options' `Auto save time (minutes)` and `Font Size`, two level-editor windows; the plain data-panel sliders (the volumes) and the character editor's bars post nothing (**Verified**: the only creators are `FUN_1409151d0`, `FUN_1403f0260`, `FUN_140773480`, `FUN_14010d8d0`, and `FUN_1406f65a0` is the only `Slider` poster); the character editor's Done, and a jailer's release of a prisoner of the player's faction that is no slave (`Task_ReleasePrisoner` start `FUN_1403570a0`, with "{1} has been released from prison."; slave state `FUN_1405c8aa0` 0) |
| `Prospect_Click`; `Prospect_Results` | the HUD Prospect button when it gives a character the prospecting task (`FUN_140721800`; closing the open window is silent); the Prospecting Results window shown (`FUN_14049f180`), a second after the click ([Prospecting](game/ui-screens.md#prospecting)) |
| `Research_Tab` (`Research_Tabs`) | a pick in the overview research tab's type list (`ResearchTypeList`; `FUN_14049b5e0`, not for a deselect); the switch value is the list item's text, the RESEARCH `category`. **Verified** bank: five values, `Industry` and `Defense` resolved by hash, three **Unknown**; an unmatched value is silent |

`Inventory_Items` (`FUN_14075e360`, **Verified**): WEAPON and CROSSBOW by `material` (`Weapon_Metal`, `Weapon_Wood`); ARMOUR by `material type` (`Fabric`, `Leather`, `Robotic_Component`, `Steel_Bar`); ITEM, CONTAINER, NEST_ITEM
and MAP_ITEM by `inventory sound` (`Backpack`, `Building_Material`, `Fabric`, `Flour`, `Food`, `Kits`, `Leather`, `Luxury`, `Narcotics`, `Ore`, `Potato`, `Robotic_Component`, `Rum`, `Steel_Bar`, `Tools`, `Water`, `Wheat`,
`Armor_Plating`, `Blueprints`, `Meat`); LIMB_REPLACEMENT `Robotic_Component`. The `Notifications` bank also has `Raid` and `Under_Attack` and three unresolved values the exe never passes. **Unknown:** the MyGUI events behind
Hover; whether the editor's speed reset posts `Game_Speed_Normal`; what Wwise does for a NULL switch value.

Meitou (`UiSounds` in `Meitou.Game.Audio`, `InterfaceSounds`, `UiAudio`): the host plays what `PlayerInterface.UiSound` receives. Hooks: `ExecuteUiAction` (HUD actions), `FaithfulAction` (the original screens' widgets),
the commands `Say` sends (orders, item moves, dialogue choices; `AddJob` and the Shift Medic / Rescue commands as `Permanent_Job`), and a poll in `Draw` for windows opening and closing, the title button under the pointer, the speed keys (F2 to F4, when the clock moves to a new speed without a button), a building of the player's finishing
(`Building_Complete`) and a research finished or a building unlocked by a blueprint (`Thing_Complete`, one a frame; the sim also queues `DismantleDone` for a finished dismantle and `BountyPaid` for a reward, played as `Thing_Complete` / `Bounty_Fulfilled`).
A trade window plays `Sell_Item` for its seat once the deal completes (`TradeSystem.ReportDeal`), including a partial stack or a held item.
The prospecting, research tab and biome sounds are posted where the exe posts them: the HUD's Prospect action when it gives the task (`Prospect_Click`), the results window opening (`Prospect_Results`, in the poll), a type list pick in the overview (`Research_Tab`),
and the banner (`New_Biome`, `BiomeBanner`).
`Building_Click`: selecting a building (`SetBuilding`, so a click on the one already selected sounds again) switches `Buildings_Click` by the BUILDING's `select sound` (`UiSounds.BuildingSound`) and posts nothing for 0. The switch values are the exe's table at
`0x141e17308` read by `FUN_1405504a0` (**Verified**: read from kenshi_x64.exe; 1 `Bed`, 2 `Dummy`, 3 `Farm`, 4 `Generator`, 5 `Grain_Silo`, 6 `House`, 7 `Mine_Ore`, 8 `Mine_Stone`, 9 `Research_Bench`, 10 `Store_Armor`, 11 `Store_Building_Materials`, 12 `Store_Flour`, 13 `Store_Ore`,
14 `Store_Prisoner`, 15 `Store_Rum`, 16 `Store_Stones`, 17 `Stove`, 18 `Well`, 19 `Wind_Generator`, 20 `Chain_Bench`, 21 `Fabric_Loom`, 22 `Leather_Bench`, 23 `Medical_Desk`, 24 `Plate_Station`, 25 `Shop_Counter`, 26 `Smithy`, 27 `Stone_Processor`, 28 `Armorer`, 29 `Bar`, 30 `Boxes`,
31 `Campfire`, 32 `Gate`, 33 `Gen_Goods`, 34 `Hive_Hut`, 35 `Lamp`, 36 `Long_House`, 37 `Outhouse`, 38 to 42 `Store_Armor`, `Store_Building_Materials`, `Store_Flour`, `Store_Ore`, `Store_Prisoner` again, 43 `Tailor`, 44 `Tower`, 45 `Travel`, 46 `Turret`, 47 `Wall_Metal`,
48 `Wall_Station_House`, 49 `Wall_Stone`, 50 `Wall_Wood`, 51 `Wood_Obj_Big`, 52 `Wood_Obj_Small`). `Building_Lock_Unlock`: Meitou's stand-in for the Security button is the
building menu's Lock Doors / Unlock Doors verb (all the doors at once; `Build_Lock` is the state before the press). `Create_or_Load_Game` comes from `MusicDirector.OnCreateOrLoadGame`, `Hover` from the poll.
`UI_Generator` comes from the building panel's power toggles ([above](#machine-sounds-meitou)); `Create_Character` on a release from the jailer's release (`LockSystem.FreeBy`,
`SoundKind.ReleasedFromPrison`, same test as the exe). `Slider`: a press on an advanced options slider's track (`MyGuiEvent.Press`) or arrow, on the new game and import screens (`InterfaceSounds.SoundForAdvancedSlider`), and on sliders in Meitou's settings menu (`SettingsMenu`); the drag after it is silent, and so are the editor's bars. Meitou's native HUD kit (`KitInput.PlayClick`, wired by `HudComposer`) and settings menu post `General_Click` on button/element clicks (floor arrows post `Change_Level`). `Building_Place` is `Indoors` for a ghost on a building's floor (a parent building), else `Outdoors`.

## Meitou's player

`src/Meitou.Game/Audio`: `AudioSystem` wires these together for a host (the viewer, the game); any missing part (no exe library, no device) leaves the
host running without sound.

- `WwiseCodebookLibrary.Load` reads the codebook library from `%LOCALAPPDATA%\Meitou\audio\codebooks.bin` (72 KB), made from the exe the
  first time and remade when the exe's size or date changes (54 ms from the exe, 14 ms from the cache).
- `WwisePlayer` loads a bank on a worker (reads it, converts every WEM to Ogg Vorbis in parallel: about 130 ms for a biome bank) and then
  hands it to the audio thread. Events wait (up to 10 s) for their bank. It interprets:
  - **Actions**: play (with the action's fade-in), stop (every playing instance whose node is the target or below it, with the fade),
    set state, set/reset volume, pitch, low-pass and bus volume offsets (faded, in dB; per game object for scope 3), the delay property, and effect
    bypass ([reverb](#reverb-and-aux-buses)). Stop with scope 3 only reaches sounds started on the posting game object.
  - **Sounds** loop by their loop property (0 forever). **Random/sequence containers**: continuous ones (flags bit 3) play one child after
    another (back to back; transition mode 3 waits the transition time; mode 5, the trigger rate, starts each child that long after the last one
    started, overlapping or not), forever or for the loop count; step ones play one child. The transition time is the stored one plus a random roll in
    its range plus its parameter curves of id 7 (seconds), never below 0 (**Verified**: `FUN_140b27620`). The trigger rate counts from when a child's sound
    starts, after its own initial delay, and nothing follows the last child (**Verified**: the sound schedules the next child, `FUN_140b18fe0`). After a
    child that cannot play, the next comes after ten mix buffers (1024 frames at 48000 Hz), in modes 3 and 5 after the transition time if that is
    longer (**Verified**: `FUN_140afe760`). Random
    picks by weight, skipping the last *avoid repeat* picks. **Layer containers** play all children, each scaled by its layer's crossfade
    curve. **Switch containers** with `ContinuousValidation` swap children with fades on state changes and wait even when silent;
    step switches select once per play and end with their children. **Verified** against `SFX_General_Bank` in `WwisePlayerInstallTests`:
    repeated footsteps release all roots; a surface change does not interrupt a playing footstep or restart finished ones. Step/continuous semantics:
    [Wwise guide](https://www.audiokinetic.com/en/public-library/2024.1.5_8803/?id=defining_contents_and_behavior_of_switch_containers&source=Help).
  - **Initial delay** (property `3B`, seconds): every play of a sound or container first waits its own delay, plus its parameter curves of id 6 and a
    random roll in its range. A child of a looping container waits again each time it comes up, which is how a bank spaces out a repeated noise.
    **Verified** (`FUN_140b00420`, called by the one play routine of every node, `FUN_140a92dd0`, before the node's own start; the deferred plays, the
    next child of a continuous container among them, start through it at `0x140b02b3b`). A play that still waits counts toward no
    [playback limit](#playback-limits). **Meitou:** the wait ends on a mix block (23 ms), as an action's delay does, and music nodes do not wait
    (engine choice: their segments keep their own time).
  - **Gains** add up from the sound to the top of the hierarchy: volume properties (dB), a random roll in each node's ranges per play,
    RTPC curves of the game parameters, then the output bus and its parents (bus volume, the slider curves). Volume curves store y as
    linear gain − 1 (below). Pitch (cents) resamples; low-pass runs a one-pole filter.
  - **3D paths**: a positioned container's one-shots pick a random path and move along its vertices (listener-relative x, z); the player
    pans them left/right by direction (equal power). The ambience has no attenuation and no sends, so these get neither distance gain nor reverb.
  - **Positions, attenuation, reverb**: [below](#game-objects-3d-and-attenuation).
- `AudioOutput` keeps four blocks of 1024 frames (23 ms each at 44100 Hz) queued on one OpenAL Soft streaming source, refilled by a thread. Every 0.5 s it checks
  `ALC_CONNECTED` and the output list; it reopens the device with `alcReopenDeviceSOFT` when it is lost or another output is due
  ([Output device](#output-device)), since OpenAL otherwise stays silent until restart (issues #309, #1525).
- `AmbienceDirector` is the game's rules above: biome under the pivot, day/night, `Camera_Zoom`, `Time_in_Game`, rain and wind. Two
  fixes of the game's bugs, each a switch on the Fixes settings page (off plays as the game): the delayed-load suffix bug is not copied (the right event always plays; `Ambience after loading`), and the wind is stopped with
  `Weather_Wind_End` (`Wind stops`; off posts the game's `Weather_Wind_Stop`).
- **Music engine** (`WwisePlayer.Music.cs`; the layouts and meanings are in [wwise-bnk.md](formats/wwise-bnk.md#music)). Music nodes are
  instances in the same tree as the sounds, so fades, stop actions (also on an ancestor, across banks), the gain chain up to the music bus
  (`BA70EAC8`: −4 dB, the `User_Volume_Music` curve) and the voices are the same code.
  - **Switch** (`MusicSwitchInstance`): the decision tree is read with the current values of its groups (the child keyed with the value,
    else the one keyed 0; `SetSwitch` shares the state table). When a value changes during playback the playlist playing is held after its
    current segment and the new pick starts at that segment's exit cue; a change back before the cue cancels it; once the last segment's cue has passed (only its tail left) a change does nothing.
  - **Playlist**: the tree is walked lazily, the next segment pulled at each exit cue and started there, the old one's tail sounding on.
    Segment items repeat by loop count (0 forever); groups make loop-count passes of one child (step) or all (continuous), in order
    (sequence) or by weight (random; shuffle = weighted without replacement). Avoid-repeat history and sequence positions are kept per
    playlist group across plays. A segment whose bank is not loaded is skipped.
  - **Segment**: one voice per clip at segment time `PlayAt + BeginTrim`, played from the begin trim to the end trim; silences hold the time.
  - **Timing.** A start is placed at the output frame at or after the exact time inside the block being mixed, with the fractional part as
    the clip's starting phase, and a clip fades into silence over its last frame, so a segment that follows another at its cue leaves no
    gap and no overlap: the main theme's 281.7 s loop, 12,423,326.475 output frames long, repeats without a missing or doubled frame.
  - Plays are not exclusive: a `_Play` posted while the last still sounds (a short `Music frequency`) starts a second instance unless a
    [playback limit](#playback-limits) turns it away. Not done, since no Kenshi bank needs it: stingers, transition segments, special track types, clip
    automation, the transition rules' fades, `continue playback`, the radio's 3D attenuation. `UnloadBank` cuts what plays from the bank,
    drops its recordings and objects (those of the same id in another loaded bank stay).
- `MusicDirector` is the game's music rules above. `Update(music)` each frame takes the `music` of the region under the pivot (null when
  none): on a change it sets the `Biomes` switch and remembers `Music_<Name>_Play` (when the bank is loaded, else after loading it; the
  first change unloads `MT_Music_Bank`); a real-time stopwatch timer (first deadline construction + F, then now + F × (0.8 + 0.6 r)) posts
  the remembered event when set and `Music volume` is above 0, moving the deadline either way; no `_Stop` is ever posted; a biome bank
  not current for 60 s is unloaded. `StartMainTheme` (loads `MT_Music_Bank`, posts `Boot_Up_Game`, pauses the timer) and
  `OnCreateOrLoadGame` (posts `Create_or_Load_Game`, resumes it) are for a host with a title screen (the game, see below); the viewer has none and does not call
  them. `Music frequency` (minutes, default 5) and `Music volume` (default 0.5, sent as `User_Volume_Music` × 100) come from `AudioSettings`.

### Volume curves (Observed)

All 111 volume RTPC curves in the version-112 banks (scaling 2, "dB") have y between −1 and +0.08, while pitch curves are in cents and
low-pass curves in its units. Read as **linear gain − 1** (−1 silent, 0 unchanged), they make sense everywhere: the sliders' curves are
silent at 0 and unchanged at 100, the critters fade out with height. The player multiplies the gain by 1 + y. Not checked against Wwise
itself.

### Levels (Observed)

The ambience is quiet: the Desert bed is mastered at −45 dBFS RMS (the general sound effects at −25 to −33), its layer container takes
12 dB, the slider's default another 8.5, so the desert by day mixes at about −66 dBFS RMS. That is what the banks say; whether the game
sounds the same was not measured. The viewer's `--audio-gain <dB>` raises the whole mix.

The music at `Music volume` 0.5 (`User_Volume_Music=50`): the main theme's loudest second is about −29 dBFS RMS, a biome play's about −37 to −45
(one segment per layer, so seconds of silence between pieces). `Init.bnk` defaults the parameter to 100 (the curve is half at 50, so +6 dB),
which is what the offline render uses unless told.

### Game objects, 3D and attenuation

What the game does (**Verified**, `FUN_140259620`, `FUN_140258410`): it registers object 100 (`Music`) and 110 (`GUI`); every event of the
ambience, weather and music posts on 100, `Create_or_Load_Game` on 110. Point emitters (AMBIENT_SOUND records) each get an object id from a counter:
register, `SetSwitch("Emitters", name)`, `SetPosition` with a zero orientation, `SetRTPCValue("Intensity")`, then `Start_Emitter` / `Stop_Emitter` on it. The exe
never sets aux sends, output bus volumes or occlusion (the wrappers exist, unused), and registers the plug-ins silence source (`0x65`), RoomVerb (`0x76`),
parametric EQ (`0x69`), compressor (`0x6C`) and one effect `0x6E` (Unknown).

- **Listener.** The game's `SetListenerPosition` call (`FUN_1406b0140`) puts the camera's up vector in the front slot and leaves the top slot unset (**Verified**
  by disassembly), so its 3D panning follows no real direction. Meitou's listener has the camera's true front and up (`AudioSystem.SetListener`); there is no
  Faithful switch, since the game's behaviour is a broken orientation that cannot be reproduced (and no new option may be added). The Audio settings' Hear from
  switch (`UserConfig.HearFromSelected`, default Camera) moves the listener, the distance limits and the building test to 160 units above the first selected
  character (the camera while none is); the orientation stays the camera's, so the pan matches the screen.
- **Objects.** `WwisePlayer` registers an object on first use. A sound posted on an object remembers it; its position (`SetPosition`) is read each block
  (lock-protected). Object 0 is the default object and is never placed. An object never placed is heard at the listener. `UnregisterObject` ends its sounds and drops its posts still waiting for a bank or a delay.
  `SetSwitch` and `SetParameter` take an object (0 = global); a value set on an object wins over the global one. An object-scoped Stop (scope 3) only stops
  sounds started on the posting object.
- **Position.** A node whose positioning is game-defined (3D, no paths) is placed at its object. Distance and pan come from the object's offset in the
  listener's frame (`Spatial.Locate`): the pan is side over horizontal distance, front and back folded, pulled to the centre within 50 units, then the
  equal-power law. Paths (3D type 3) move relative to the listener as before.
- **Attenuation.** The node's [attenuation](formats/wwise-bnk.md#attenuation-14) gives the dry gain (curve 0 at the distance, linear gain − 1 as for
  RTPC curves; zero beyond the last point), the low-pass (curve 3) and, only for a placed object with a front, the cone (full inside the inner angle,
  the outside volume and low-pass beyond the outer, linear between). Measured by rendering: a sound 100 / 200 / 300 / 500 units away fell by about
  8 / 18 / 26 dB / to silence against the one at the listener, and was louder on the side it was placed. The emitters (AMBIENT_SOUND) are placed with a zero orientation, so cones are inert there.
  **Characters** (`FUN_1405cfd90` copies the position and a facing vector into the object's placement, **Verified** by disassembly; what Wwise does with that vector, whose second
  orientation slot looks unset like the listener's): the impact sounds (the hit and parry variants of `Impact`) use attenuation `2E5501C5`, the only one with a cone, 90° / 245°
  and −6 dB with no low-pass. Logged in a sandbox fight (listener 150 to 180 units away), a blow's dry gain was 0.30 for a fighter facing away from the listener (angle 150°),
  0.40 at 86° and 0.55 facing it, at the same distance: half the amplitude on and off. Meitou places characters without a front (engine choice), so no sound has a cone.

### Reverb and aux buses

- **Which reverb** is switched by the game's Bypass-effects actions ([wwise-bnk.md](formats/wwise-bnk.md#buses)): `Enter_<biome>` turns the outdoor reverb on, the
  building events turn the big or small indoor one on and the outdoor one off, `Leave_Building` reverses it. `WwisePlayer` keeps the bypass bits per aux
  bus and applies the actions; hosts can also call `SetAuxBypass(auxBus, bypass, slots)`.
- **Which sounds** reach it: the nearest node with aux-send bits 04/08 sends to the bus ids it lists (`SFX_General_Bank`: 6 nodes, `VO_Bank`: 1, to both
  aux buses), the level being the voice's level times the attenuation's aux curve (usually the dry curve) and the output bus gain (Meitou's choice).
  Every ambience and weather node has no sends, so the beds never go through the reverb.
- **The reverb** (`RoomReverb`, a clean-room approximation of RoomVerb, **Observed** parameters in [wwise-bnk.md](formats/wwise-bnk.md#effects-18-and-19)):
  Freeverb-style, 8 damped combs and 4 Schroeder all-passes per side with a stereo spread, comb feedback set for the effect's decay time, damping from
  the HF damping parameter, a pre-delay of up to 250 ms, a 250 Hz input high-pass (below it all combs add coherently), input normalisation, the wet level
  the root-sum-square of the two wet level parameters scaled by the effect's RTPC curves (the outdoor one follows `Camera_Zoom`). A bypassed reverb takes no
  input and rings out; slots of one bus run in parallel (Wwise runs them in series). A silent tail is skipped.
  Measured by rendering: decay about 3.5 s (big indoor), 0.9 s (small), 2 s (outdoor); the level is near unity.
  Unknown: which wet level is early reflections or tail, the pattern id and millisecond bytes, the outdoor pre-delay curve.

### Voice cap

Meitou's rule, the Audio settings' Sound voices slider (`AudioSettings.Voices`, kept in meitou.user.json: 16 to 256 in steps of 8, Meitou 96, the top
"All" mixes every sound; the viewer uses 96). Each block the player works out every sound's gains first
(`SoundInstance.Prepare`: the node chain, buses, place and attenuation), then mixes the music and that many of the loudest
other sounds at the listener (dry or sent); a sound mixed in the last block counts 1.5 times as loud, so one at the edge does not flip every block. The rest
are silent: one heard last block first fades out over a block, then its voice keeps its clock without decoding (`Voice.Skip`); back among the loudest it
fades in over one block, from the place its clock says when that is still inside the decoded frames or the clip's samples are shared (`PcmCache`), else (a
stream) from where it stopped; a one-shot that ran out meanwhile ends. Trimmed music clips are never
capped. A stream is never sought: NVorbis 0.10.5's `SeekTo` does not work on the converted WEMs (**Verified** on the install's banks: a fresh reader, one
seek, one read of 4096 frames against the straight decode, 12 places in each clip of 15 s or more; of the first 1601 seeks 60 never returned from the read,
131 threw `GranulePos mismatch` and 138 gave other samples). A read that never returns stops the mixer: every sound gone until restart, nothing in the log
(issues #538, #542; the quiet ambience beds are the first voices capped in a crowd, and sought when they came back). The game's own Wwise limits (`STMG` max voices and volume threshold, read but not modelled; each node's max instances, [below](#playback-limits)) are not this rule. The `--quit-after` log
shows how many sounds were capped. After the mix a peak limiter (both modes, `AudioOutput.Limit`: ceiling 0.89, instant attack, 0.15 s release) turns a
loud sum down instead of hard-clipping it at the 16-bit conversion.

Starting a sound is the real cost of a big fight: opening a Vorbis stream (its codebooks) took about 1.7 ms and every voice decoded its clip again, so
hundreds of footsteps, swings and hits a second overran the audio thread (**Observed** with `meitou-tools audio render`: 700 hits and grunts in 8 s cost 1.7 s
of mixing). Clips up to 20 s are decoded once and shared by their voices (`PcmCache`, up to 256 MB; longer clips, the music and anything past the budget
stream as before): the same render takes 0.57 s, about 0.3 ms a sound once its clip is decoded. A capped voice on shared samples catches up by moving its place.

### Playback limits

A node's advanced settings ([node base](formats/wwise-bnk.md#node-base) item 8) may limit how many of its plays sound at once on one game object.
`WwisePlayer.AdmitPlay` applies a limit when every reading of the format agrees: the node sets max instances, overrides its parent's limit (bit 3)
or has no parent, sets neither bit 1 nor bit 2, and each play sounds one voice at a time (a sound; a step or uncrossfaded continuous random or sequence
container; a step switch container with at most one child per value), so counting plays and counting voices are the same. A new play of the node or of
anything under it (not a child of a play already inside it) on a full object is turned away when bit 0 is set, else the oldest plays are stopped at once.
Plays that are fading out do not count, nor do plays that still wait out an initial delay. The mixer indexes root plays by game object in posting order for limits, stops and switches.
Each block runs the commands queued at its start so voices advance and expire even when a battle keeps posting new sounds.
A sound that ends while it is heard (stopped by a full limit, by a stop without a fade, or with its object or bank) leaves the mix over one block, as one
the [voice cap](#voice-cap) silences: cut between two samples it clicked (issue #3822; engine choice, how Wwise ends such a voice is not read).
Not applied (left unlimited): bit 2 (15 containers of `SFX_General_Bank`; it is set only together with bit 3),
layer containers and other nodes that sound several voices at once.

**Observed** (`meitou-tools audio` on the install's banks): of the 24 banks only `SFX_General_Bank` limits, 47 nodes (the footsteps switch
`16468A94` at 1 per object, about 40 containers under the actor-mixer `3808BFD8` at 1 to 4). The Vanilla Style Music Expanded mod (Workshop
3436247219) relies on it: its four endless music containers (limit 1, bit 0) are played by every biome's `Enter_` event, which stops the other three
but not its own, so without the limit each day/night or biome change stacked another song (issue #1586; reproduced with `audio render`).

### Hearing range

Meitou's rule, the Audio settings' Sound range slider (`AudioSettings.Range`, meitou.user.json: 1 to 4 in steps of 0.25, Faithful 1, Meitou 2, which the viewer
also uses). `WwisePlayer.Reach` divides every distance before it is read: the attenuation curves (dry, aux, low-pass) and the game-side limits
(`WwisePlayer.HeardDistanceSquared`: character tracking and event limits, door and turret ranges, the AMBIENT_SOUND ranges). The pan uses the true
distance. More reach means more objects and sounds at once, which the [voice cap](#voice-cap) bounds.

### Output device

The Audio page's Output device row (`UserConfig.AudioDevice`, `audioDevice` in `meitou.user.json`; not in the launcher): Automatic, the system default, or
one output by OpenAL Soft's name for it, shown without the `OpenAL Soft on ` prefix. A change moves the sound at once. Automatic follows the default when
it changes; a chosen output that disappears plays on the default until it is listed again, then moves back. Under Proximity voice chat, the Voice output
device row (`UserConfig.VoiceOutputDevice`, `voiceOutputDevice`) defaults to Same as game (mixed into the main output); picking a device opens a
second `AudioOutput` using `ALC_EXT_thread_local_context` (`alcSetThreadContext`) so voice chat plays on that output independently. A worker
thread reads the list, the default and the microphones every 0.5 s (`AudioOutput.List`, serialised across concurrent outputs), and the audio thread acts on them when they are there. Read on
the audio thread itself they broke the sound (**Observed**, issue #3822, OpenAL Soft on Windows, one output and two microphones, processor busy: 39 ms
median and up to 105 ms for all three, against 85 to 93 ms of queued blocks; with the microphones alone a
steady tone broke off 14 times in 150 s, and never with the worker).

- **Names** (Verified, OpenAL Soft 1.23.1 on Windows, `alcGetString` printed for each enum): only `ALC_ALL_DEVICES_SPECIFIER` (0x1013, the list with
  no device, the output it plays on with the open one) and `ALC_DEFAULT_ALL_DEVICES_SPECIFIER` (0x1012) carry real names (`OpenAL Soft on
  Speakers (...)`); `ALC_DEVICE_SPECIFIER` and `ALC_DEFAULT_DEVICE_SPECIFIER` give `OpenAL Soft` for every output.
- **No HRTF** (Verified, OpenAL Soft 1.23.1: source `aluInitRenderer` and the WASAPI, PulseAudio and PipeWire backends; the bundled Windows DLL
  queried on a device `alsoft.ini` calls headphones, and rendered on a loopback device): with no context attribute it turns HRTF on for a stereo
  output the system reports as headphones (on Windows also a headset) and filters the finished mix as two virtual speakers: a left-only noise keeps
  45 % of its energy on the left, 5 % crosses to the right, and the response is uneven, so it sounds muffled (issue #3513).
  `OpenAlBackend.FinishedMixAttributes` (`ALC_HRTF_SOFT` false) goes to every context (`AudioOutput`, the launcher's `VideoAudio`) and to every
  `alcReopenDeviceSOFT`, which without it turns HRTF on again. A stereo output then gets the mix's channels as they are (bit for bit on loopback).
- **PulseAudio's library on Linux** (Observed, OpenAL Soft 1.23.1 and 1.25.2 on Arch with systemd 262, with `ALSOFT_LOGLEVEL=2` and the
  loader's `LD_DEBUG=files`): OpenAL Soft drops a backend whose library leaves a loader error (`dlerror`) behind, also when the load
  worked. `libpulse.so.0` brings in `libsystemd.so.0`, whose start-up code leaves one (it looks up libc functions that are missing, such as
  `keyctl`), so the PulseAudio backend is lost whenever nothing loaded libsystemd before: the sound then goes through ALSA or JACK, or
  there is none (`audio     off: no audio output device`) where OpenAL's `drivers` setting names only `pulse`. On Wayland GLFW's start loads
  libsystemd (libdecor's plugin), on the main thread while a worker opens the sound, so the result differs from one launch to the next.
  `OpenAlBackend.Preload` (Core) therefore loads `libpulse.so.0` before every first OpenAL call (`AudioOutput`, `AudioCapture`, the
  launcher's `VideoAudio`): with it loaded already, `AudioOutput.TryOpen` opens the output where it returned none.

### API for event sources

For a host that posts its own events (footsteps, combat, UI, voices, emitters), through `AudioSystem.Player` (a `WwisePlayer`):
`Post(event, gameObject)` (a name or id), `SetPosition(gameObject, position, front)`, `RegisterObject` / `UnregisterObject`, `SetSwitch(group, value, gameObject)`,
`SetParameter(name, value, gameObject)`, `SetAuxBypass`, and `AudioSystem.SetListener` / `SetPaused` / `Apply(AudioSettings)`. `AudioSystem.MusicObject`
(100) and `GuiObject` (110) are the game's ids; pick other ids for emitters. `SFX_General_Bank` (loaded with the ambience) holds the effects. Events found by
hashing the exe's strings: about 71 of its 88 (`Footsteps` `8E31CC26`, `Start_Emitter` `AEB16404`, `Stop_Emitter` `AE9274C2`, `Impact` `C2299AA7`, `Attack`, `Door_Open`, the UI
and `Game_Speed_*` events) and 6 of the 14 in `VO_Bank` (`VO_Creature_*`, `VO_Get_Hit`). Switch groups confirmed by hash: `Door_Type`, the weapon groups,
`Impacts`, `Break`, `Armor_Worn`, `Surface_Material`, `Consume`, `Notifications`, `Stats_Preview`, `Inventory_Items`, `Building_Place`, `Buildings_Click`,
`Emitters` (`2488FB4C`; values such as `Furnace`, `Stone_Processor`, `Generator`, `Research_Bench`); game parameters `Movement_Speed` (`5A988332`) and others.
Open for the next wave: which event each game action posts and on which object, and the footstep switches. Interiors and emitters: [Interiors](#interiors), [Point emitters](#point-emitters).

### Mod sound banks

**Observed** in RE_Kenshi's source (`Sound.cpp` `LoadQueuedBanks`, `Settings.cpp`): the banks the enabled mods' `RE_Kenshi.json` list
under `SoundBanks` ([data entries](formats/rekenshi-data.md)) load after `Init.bnk` and before every game bank, mod by mod in load
order; each is looked for under `data/audio/` and, when not there, at the path as written (`$(modroot "Name")` expanded). Its source
says the order is so that mods' sounds override the game's. Mod banks are never unloaded.

Meitou (`ReKenshiFile.ModSoundBanks`, `WwisePlayer`) does the same: mod banks are read on workers at start and handed to the audio thread in
order, and every game bank waits for them before its own hand-over; the player keeps the first object and recording of an id, so a mod
bank's event, node or recording with a game bank's id replaces the game's. Their recordings may be Wwise Vorbis or 16-bit PCM (codec
`0x00010001`, [PCM](formats/wwise-bnk.md#pcm)); a recording of another codec, or one without a sample frame, is logged and left out with
the rest of its bank kept, a bank that cannot be read is left out whole, an entry that is no path loses that bank alone, and the game's
sound goes on. **Observed** with FSE-ShoddyMuskets (Workshop 3090308700): its bank is found through `$(modroot)`,
its 9 PCM recordings decode, and the 9 events it adds are the names its ANIMATION_EVENT records post (`Musket1` to `Musket5`,
`MusketDouble`, `MusketFinish1` to `3`), which [animation events](#characters-footsteps-combat-voices) play. A code mod plays any loaded
event by name with `PostSound` ([modding](modding.md), "Sounds").

**Observed** with Vanilla Style Music Expanded (Workshop 3436247219, banks dumped with `meitou-tools audio`): it lists a 1.36 GB bank named
`Dunes_Music_Bank` and 13 empty 32-byte banks named after the other music and `SFX_Amb_*` banks. The big bank holds the 20 biome `Enter_` events (the
ids of the game's), so it replaces the ambience beds with four looping music containers on the master bus `E2B7BC37`, which has no RTPC: the
`Music volume` slider (`User_Volume_Music`, on the music bus `BA70EAC8`) cannot turn that music down, in the original as in Meitou.

### Generated sounds

Meitou's own: a clip may carry an `ISampleStream` instead of recorded samples (`MediaClip.Stream`); its voice asks the stream for each block's
frames as it plays (no shared decode, no rewind; a silent voice's skipped frames are not made). `WwisePlayer.PostStream(stream, rate, object,
volumeDb, playing, reach)` plays one as a looping loose sound on the object until `StopPlaying`, through the SFX bus, full at the object and
falling linearly to silence at `reach` units (1000 by default; one attenuation made per reach); its clip leaves the media once its voice
holds it. Code mods play streams through `ModContext.Streams` ([generated sounds](modding.md#generated-sounds)).

### Not done

The callers that post effects, the game's `STMG` voice limits (Meitou has its own [cap](#voice-cap)), the playback limits not applied ([above](#playback-limits)), obstruction and occlusion (the game uses none), serial effect slots and the cone as Wwise draws it.

## In the viewer and the game

On by default; `--no-audio` turns it off, `--audio-gain <dB>` raises or lowers everything. The console (the game's `log.txt`) prints the device, or
why there is none: the host then runs silently. The `--quit-after` log's `audio` line shows the biome, day or night, rain, wind and the number of voices, and the music: the
main theme or the remembered biome music, seconds until the timer next posts it, music voices (`AudioSystem.StatsLine`; paused shows). Both hosts feed
`AudioSystem.Update` each frame (region under the pivot, weather, hour, sunrise and sunset, eye height).

- **Viewer** (`InteractiveSession.UpdateAudio`): pivot = the camera's target, eye = its position, the viewer's hour; no title screen, so no main theme.
- **Game** (`GameSound`): the audio is made on a worker while the window and the world load. Pivot = `camera.Target` and eye =
  `camera.Eye` (the strategy or free camera as drawn), hour, sunrise and sunset from the game clock (`session.Clock`), region and weather from the
  weather scheduler (`gpu.Weather`). Each frame it also sets the listener from the camera (`camera.Forward` and the true up) and `SetPaused(session.Simulation.IsPaused)`
  (paused or speed 0): `Pause_Game` / `Resume_Game` post on object 100. `SFX_General_Bank` loads with the ambience banks.
  - **Audio sliders.** The settings menu's Audio page has the original's seven (`Music volume`, `Ambient volume`, `Footstep volume`, `Sfx volume`, `UI volume`, `VO volume`, `Music frequency`;
    [settings.md](formats/settings.md)), kept in `meitou.user.json` (`audio`); the first run takes them from the install's `settings.cfg`. They apply at once (`AudioSystem.Apply`),
    where the original applies them when its options close. Meitou adds Output device ([Output device](#output-device)), Sound voices ([Voice cap](#voice-cap)), Sound range ([Hearing range](#hearing-range)) and Hear from (Listener, above).
    The viewer still reads `settings.cfg` once at start.
  - **Title screen.** `StartMainTheme` when the world is up and the title is open (either UI mode: the faithful title or the Meitou game menu).
    While the title is open the host does not update the ambience or the music (if it did, its first biome call would unload the theme's bank), so no `Enter_` event or
    music-bank unload cuts the theme. A new game or a load posts `Create_or_Load_Game` (5 s fade) as it starts; `--new-game` and `--load` skip the
    title and start no theme. Importing is not offered by the game's menu.
  - **Return to the main menu** (Meitou's choice: the original has no such path): the ambience is ended (`AmbienceDirector.Silence`: `Leave_<biome>`,
    rain and wind end) and `StartMainTheme` runs again, so the menu sounds as at start-up; the next game's first update re-enters its biome.
  - **World sounds** (`WorldAudio`, each frame after the ambience): the building under the pivot (`InteriorSounds`, [Interiors](#interiors)) and the building emitters (`WorldEmitters`,
    [Point emitters](#point-emitters)) with the eye as the distance origin. The level's emitters are read once on a worker (`WorldObjects.Emitters`), a player-built site's when it completes. The main menu ends the
    interior ambience and stops the emitters. It also adds the effect emitters (sky beams) and the turrets' movement sounds ([Other world-side events](#other-world-side-events)); robot spiders are in `CharacterSounds`. The console prints the number of emitters read; the end-of-run line `audio     world:` shows indoors or outdoors, emitters playing of
    all, and the nearest one's name and distance.
  - **Characters and interface.** `UpdateAudio` also calls `CharacterAudio.Update` (`GameSound.Characters`, [Characters](#characters-footsteps-combat-voices)); the interface sounds are on from `AttachAudio`, also on the
    title screen (`UiAudio`). `VO_Bank` loads with the first character. The `--quit-after` log shows `characters: N characters, N footsteps, N swings, N impacts, N voices, N interface sounds`.
  - Not in screenshots, `--headless`, the other headless paths or tests: only the interactive run creates the audio.

## Tools

- `meitou-tools audio` surveys the banks; `audio <bank>` dumps a bank's events and tree; `--decode` decodes its WEMs; `--wav <folder> [id]`
  writes them as WAV.
- `meitou-tools audio render <seconds> <out.wav> [Bank.bnk …] [Event …] [Parameter=value …] [Group:State …]` mixes events offline (no
  sound card) and prints the level each second, e.g.
  `audio render 60 desert.wav SFX_Amb_Desert.bnk Camera_Zoom=5 Time_in_Game:Day Enter_Desert_Day`. A word of eight hex digits is an event
  id (`audio render 290 mt.wav MT_Music_Bank.bnk User_Volume_Music=50 7D68E3F0`); music: `… Dunes_Music_Bank.bnk Time_in_Game:Day Music_Dunes_Play`.
