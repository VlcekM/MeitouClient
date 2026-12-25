# Documentation

Read only the topic/sections needed. Keep facts current; no development
diaries, asset dumps or decompiled output. Current choices: [DECISIONS](../DECISIONS.md).
Class layouts, field names and method names cited as **KenshiLib 1ce4a16** come from
[BFrizzleFoShizzle/KenshiLib](https://github.com/BFrizzleFoShizzle/KenshiLib) (GPLv3, Kenshi 1.0.65),
used as a naming reference for our 1.0.68 analysis; they are **Observed** until checked against our exe.

## Implementation

Not built, by design: the original's in-game level editor and fog editor (`Kenshi_LevelEditor`, `Fog_Editor`, Shift+F12; [UI input](game/ui-input.md)); the developer key tools listed there.

- [agent-playtest](agent-playtest.md): driving Meitou through the local TCP control channel (`--control-port`)
- [animation](animation.md)
- [bench](bench.md)
- [dedicated-server](dedicated-server.md): the dedicated server's Docker image on GHCR: mounts, port, arguments, persistence
- [engine](engine.md)
- [KenshiHarness](../tools/KenshiHarness/README.md): `kh`, driving the original game (screenshots, GUI as text, state JSON, input, Re_Dev) to check its behaviour
- [kenshi-on-macos](kenshi-on-macos.md): running the original game on macOS (CrossOver / Wine)
- [faithful-ui-parity](faithful-ui-parity.md)
- [character-renderer](character-renderer.md)
- [character-viewer](character-viewer.md)
- [characters](characters.md)
- [impostors](impostors.md)
- [launch-options](launch-options.md): every command-line option and environment variable
- [launcher](launcher.md): game release installer, mod list, presets and the server browser
- [feedback](feedback.md): the in-game feedback button and its service, issue forms and the Haiku area labels
- [macos-getting-started](macos-getting-started.md): playing and developing on a Mac: the game files, `KENSHI_PATH`, the launcher, the dev script
- [macos-port](macos-port.md): running on MoltenVK, its constraints and fixes; the app bundle and Game Mode; the native Metal path next to it
- [metal-backend](metal-backend.md): a native Metal path next to Vulkan - what the spike proved and what a second backend would need
- [metal-content-testability-plan](metal-content-testability-plan.md): the content/testability gaps and the order to close them
- [metal-performance-memory](metal-performance-memory.md): the Metal frame-rate and bounded-memory plan (baseline, targets, order)
- [metal-effects-parity-plan](metal-effects-parity-plan.md): MEP-I, the remaining Metal effect-parity milestones and ship gates
- [metal-gpu-cull-plan](metal-gpu-cull-plan.md): GPU foliage/object culling plan for Metal
- [metal-terrain-shader-plan](metal-terrain-shader-plan.md): Metal terrain shader optimization and parity plan
- [meitou-ui](meitou-ui.md): UI kit for the Meitou UI mode
- [meitou-ui-modding](meitou-ui-modding.md): native Meitou HUD modding API (`ModContext.MeitouUi`, `meitou.ui`, `ui-theme.json`)
- [modding](modding.md): code mods: `meitou.json`, per-mod load context, one game-shipped Harmony, tick anchors, dialogue codes, sidecar saves, UI, F10 rows
- [modding-dependencies](modding-dependencies.md): code mods building on code mods: versions, `dependencies`, shared assemblies, Arrange
- [modding-status-effects](modding-status-effects.md): status effects across mods: tags, HUD priority, compatibility rules, agent checklist
- [native-ui](native-ui.md)
- [optional-fixes](optional-fixes.md): faithful original behaviour that reads as a bug, each with a Fixes setting or to get one
- [render-clouds](render-clouds.md)
- [render-distance-benchmark](render-distance-benchmark.md)
- [render-foliage](render-foliage.md)
- [render-gi](render-gi.md)
- [render-interior-cut](render-interior-cut.md): terrain, foliage, map features and particles cut inside buildings
- [render-lights](render-lights.md)
- [render-objects](render-objects.md)
- [render-post](render-post.md)
- [render-shadows](render-shadows.md)
- [render-shafts](render-shafts.md)
- [render-sky](render-sky.md)
- [render-terrain](render-terrain.md)
- [render-title-dots](render-title-dots.md): unsolved light dots in the title scene, what was measured and ruled out
- [render-water](render-water.md)
- [renderer-native](renderer-native.md)
- [replication](replication.md): zone-chunked replication of a server world to replica clients: which snapshot members are public, per faction or per seat; the wire format, the generic record codec, commands and their server gate; the client session seam; the transports (TCP, UDP), the hub that seats clients and fans frames out, bot clients; Steam, mod parity, responsiveness; player identity (keys, proofs, the allowlist); moderation (kick, ban, mute, the players window); text chat (Global, Local, Faction); hosting and joining from the title in the same process, and the host menu; the public server list and the server browsers
- [resource-layer](resource-layer.md): the resources and the commands between the renderers and the API - the proposed neutral vocabulary
- [simulation](simulation.md)
- [audio](audio.md): what the game sends to Wwise, Meitou's player, ambience rules
- [viewer](viewer.md)

## Format research

- [boost-unordered](formats/boost-unordered.md): iteration order of the exe's hash tables
- [camera](formats/camera.md)
- [Christmas meshes](formats/christmas.md)
- [clouds](formats/clouds.md)
- [collision](formats/collision.md)
- [dds](formats/dds.md)
- [fcs-mod](formats/fcs-mod.md)
- [fogfeatures](formats/fogfeatures.md)
- [gettext](formats/gettext.md)
- [kenshilib-1068](formats/kenshilib-1068.md): KenshiLib's names at Steam 1.0.68 addresses (7,134 functions), and where a mod hears the original's events
- [localisation](formats/localisation.md): language selection, locale overlay, translations
- [havok-tagfile](formats/havok-tagfile.md): `.hkt` encoding, navmesh tiles
- [foliage](formats/foliage.md)
- [lighting](formats/lighting.md)
- [lights](formats/lights.md)
- [mygui](formats/mygui.md)
- [ogre-material](formats/ogre-material.md)
- [ogre-mesh](formats/ogre-mesh.md)
- [ogre-skeleton](formats/ogre-skeleton.md)
- [overview](formats/overview.md)
- [particle-universe](formats/particle-universe.md)
- [phs](formats/phs.md)
- [post-processing](formats/post-processing.md)
- [RE_Kenshi compatibility](formats/rekenshi.md) and [data entries](formats/rekenshi-data.md)
- [runtime-materials](formats/runtime-materials.md)
- [save](formats/save.md)
- [settings](formats/settings.md)
- [shadows](formats/shadows.md)
- [sky](formats/sky.md)
- [terrain](formats/terrain.md)
- [weather](formats/weather.md)
- [wwise-bnk](formats/wwise-bnk.md): sound banks, HIRC v112, Wwise Vorbis to Ogg
- [zones](formats/zones.md)

## Gameplay research

- [ai-tasks](game/ai-tasks.md)
- [ai](game/ai.md)
- [blood-decals](game/blood-decals.md): blood pools, smears and splashes on the terrain
- [luckyren](game/luckyren.md): Meitou luckyren Mode, characters bursting on a fatal hit (gear, blood, flying bones)
- [animals](game/animals.md)
- [birds](game/birds.md)
- [buildings-production](game/buildings-production.md)
- [carry-loot](game/carry-loot.md)
- [loot-recovery](game/loot-recovery.md): Meitou's server-side lost blueprint recovery and the multiplayer Learn in place rule
- [interior-editor](game/interior-editor.md): the original's layout editor, Meitou's read-only viewer (F10 Tools)
- [level-editor](game/level-editor.md): the original's in-game level editor (top bar, buildings tool, Save Mod), Meitou's (F10 Tools)
- [locks](game/locks.md): cages, beds, doors, lockable containers, lockpicking, shackles
- [combat](game/combat.md)
- [dialogue](game/dialogue.md): packages, line choice, conditions, effects, conversation window
- [economy](game/economy.md)
- [factions-squads-towns](game/factions-squads-towns.md)
- [formations](game/formations.md): Meitou's formation drag and per-squad shapes (Advanced settings)
- [game-loop](game/game-loop.md)
- [character-stats](game/character-stats.md)
- [pathfinding](game/pathfinding.md)
- [perception](game/perception.md)
- [ragdolls](game/ragdolls.md)
- [terrain-patches](game/terrain-patches.md): code mods reshaping the ground at run time, kept per save (Meitou's)
- [map-patches](game/map-patches.md): code mods painting the ground paint, biomes and areas at run time, kept per save (Meitou's)
- [ui-input](game/ui-input.md)
- [ui-screens](game/ui-screens.md)
