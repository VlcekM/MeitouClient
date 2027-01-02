# Changelog

What changed in each release, newest first. The release workflow copies the section of the version it builds into the GitHub release
notes and refuses to release a version without one: add a `## vX.Y.Z` section before running it, grouping `- ` bullets under
`### Category` subheadings (as in `v0.37.0`, e.g. `### Multiplayer`, `### Gameplay and controls`, `### Graphics and loading`) rather
than inline `Category:` prefixes.

## Unreleased

### Interface

- Attack move red cursor is on by default. Adjust Meitou inventory slot darkness from 0 to 100%.
- Remember inventory, trade and container window positions for one session or across restarts, with a reset button.
- Reveal interiors under the cursor or camera focus, optionally only while building. Build mode can also reveal all owned interiors.

### Extras

- Body Morph Cap limits how stats shape the body, with one slider and an option to include player characters.

## v0.63.0

### The Hub and Clans

- The Hub arena opens at restoration tier I. Enter from the Hub panel or use `/arena` to spar, fight ranked 1v1s or face NPCs for prizes.
- Tournaments support up to 64 entrants. Each pit has its own queue, with up to eight simultaneous fights at tier V.
- Follow live scores and brackets in either HUD and jump to any pit. Tournament results, champion titles and prizes survive reloads.
- Admins can schedule tournaments, seed brackets, add NPCs and referee matches in-game, on the dashboard or through RCON.
- Lowered restoration costs at every tier. Hosts can edit each tier's costs and switch Hub restoration and chat titles on separately.
- The Meitou HUD's contribution button shows restoration progress.
- Levelled homes and gate stairs, cleared gate approaches and replaced 23 residential Watchtowers with Storm Houses.
- Raised title rents to 25,000 Cats per real day for Inquisitor and Unbroken, and 50,000 for Noble.
- Other clans' names and dots now hide behind buildings and terrain by default. Change this under **Interface → Show names**.
- Resident allies now stay out of fights between players and town guards by default. Enable `--npc-ally-town-fights` to let them intervene.
- Scripted raids recalled by offline protection now return, so the Crab Tournament can continue (#4246).
- Faction, coalition and war counts include members who haven't logged in since the server restarted (#4892).

### Multiplayer and dedicated servers

- Dedicated servers now reject exact matches for another player's name, even when that player is offline.
- Raised the default login queue cap to 500 and the admission rate to six players per second, or two under heavy load.
- Kept ignored players, voice mutes and chat channels when joining the same server by name, gateway or direct IP.
- Added an optional **Whisper** tab under **Channels** in both HUDs. It blocks accidental public messages while you read private ones.
- Daily restocks now replenish animal traders' missing livestock.
- Added `--guard-lab-loot` to wait for players to leave and restore missing spider defenders before refilling lab loot (#4793).
- Added `--max-ko-minutes` for knockout timers, defaulting to 15 minutes in Clans and no cap in Co-op. Blood loss and recovery comas are exempt.
- Multiplayer prospecting shows readings immediately while the map loads in the background.

### Server administration

- Toggle nametags on the dashboard map. See distinct player totals across restarts on the Players tab or with RCON `players --json --total`.
- Admins can grant and revoke custom chat titles with optional name colours using `/granttitle` and `/revoketitle` or RCON.
- Added RCON `calm` to end town fights or clear grudges between factions. Clearing bounties also clears the issuing faction's temporary hostility.
- Added area healing to RCON, the console and the debug menu, with an option to restore lost limbs.

### Gameplay and controls

- Run lets each character use their own top speed. Only Group speed keeps everyone at the slowest member's pace.
- Walking or running past enemies no longer trains Stealth. Sneaking and crawling still do.
- Made attack range and self-preservation decisions consistent across CPU thread counts (#4885).
- **Heal Neutrals** and **Heal All** now treat Drifters, Vagrants and Slaves.
- Fixed prosthetics duplicating when removed with a backpack open (#4883, #4869, #4868, #4865).
- With **Builders fetch all they need** enabled, builders account for materials others are carrying or on their way to collect.
- Fixed benches charging for ingredients from unrelated recipes. Clothes without armour coverage now have a three-hour base crafting time.
- Hold Shift to change crafting quantities by 10 or Ctrl+Shift to change them by 100 in the queue and **Details**.
- Double-click a job in the Meitou HUD to centre the camera on its fixed workplace.
- Fixed low homeless squad spawns near player outposts and visited towns.
- Stopped town replenishment from placing unrelated squads in occupied buildings, such as private guards in public shops.

### Saves and original Kenshi compatibility

- Loading a Kenshi save preserves town trade prices and queued food and clothing. Saving again keeps survivors of squads marked dead.
- Occupied town prisoner poles keep their lock state after loading.
- Characters carried away from wandering squads stay with their carriers after loading (#4873).
- Squads remember people who haven't loaded yet, including when opening a Meitou save in Kenshi.
- Kenshi now preserves home ownership, shop and household goods, and loose items without duplicating them when loading Meitou saves.
- Buildings, wall turrets and indoor items keep their height in Kenshi. Furniture and its contents survive across zone boundaries.
- Kenshi now loads campfires, beds, seats and poles around town homes from Meitou saves and respects cleared camps.

### Interface and graphics

- Added tooltips to the Meitou map legend and pin filters, and fixed faded, misaligned entries in long right-click menus (#4862).
- Added shop sign positions to Metal Wallhouses and corrected 36 German settings descriptions.
- Navmesh view changes appear immediately without skipping queued messages. Ctrl+Shift+F11 no longer cycles the overlay on Metal.
- The game picks a hardware preset on first launch even without the launcher. Recommendations account for Radeon and Arc models and ray tracing support.
- Fixed a Vulkan startup crash. On unsupported GPUs, the anti-aliasing setting now shows and saves the fallback to FSR or TAA instead of DLSS.
- Fixed flickering shadows on spinning wind turbines and other animated parts.
- Added native macOS HDR output on supported displays, with automatic adjustment when switching screens.
- Added the F6 cinema editor, camera flights, PNG recording, Photo Mode supersampling and tiled screenshots on Metal.
- Restored furniture and lighting in the Deadlands bar on the Metal title screen (#4542).

### Loading and performance

- Local simulation downshift and dedicated server Slowshift can now drop from 15 to 10 ticks per second under sustained load and recover automatically.
- Sped up new games and headless captures, and stopped waiting for unused textures or reprocessing unchanged map and terrain patches on load.
- Reduced memory allocations during navigation builds, saves, multiplayer updates and mod rendering.
- Cut CPU work for AI, pathfinding, production and town power.
- Reduced foliage loading overhead and fixed missing ray-traced foliage when mesh preparation falls behind on Vulkan and Metal.

### Modding

- Code mods can layer up to four tattoos, scars or other images over a character's face and body with `LookExtras.Decals`.
- Buildings restored or transferred by code mods keep their ownership, furniture and contents after loading, even after town changes (#4088).
- Restored loose WAV sounds from mods in Instant Replay and replay playback (#4507, #4691).
- Fixed characters walking in place on moving modded mounts and vehicles in multiplayer.
- Removed the recommendation for SavageBulldog's Nitoryu port. The original mod and dxseba's port remain supported.

### Launcher (released separately)

- Added **Direct Connect** to the Servers tab for addresses and invite links. The launcher remembers the last address.
- Resetting graphics now keeps the default preset on the next launch.

## v0.62.0

### Multiplayer and dedicated servers

- Synced multiplayer data mods through Steam Workshop with a warned server fallback and a clearable session cache.
- Unified Help & Reports with guided bug reports, Discord suggestions, and private admin ticket conversations.
- Let crossbow bolts pass through other clans at peace outside PvP zones (#4804).
- Moved returning characters out of other players' locked buildings and gated bases when no exit is accessible.
- Sent multiplayer sparring challenges directly, removed lethal sparring, and highlighted both fighters on sparring banners.
- Struck out paid NPC bounties in both multiplayer HUDs and showed who collected each faction's reward.
- Added Clans progression and Hub restoration rules to the Host UI, and kept Hub donations and title progress after a clan dissolves and the server restarts.
- Included other players' downed animals in Heal Players, Heal Neutrals, and Heal All, and skipped non-robotic animals in Robotics (#4722).
- Recorded the attacker on prisoner execution blows.
- Reduced dedicated server CPU overhead across gate searches, live mesh rebuilds, crafting, town shops, dialogue views, and captive/patrol lookups.

### Gameplay and controls

- Added an optional setting to stock Traders Backpack Large in backpack shops.
- Consumed carried blueprints on right-click under Learn in place and let players clear already-known copies.
- Cleared the stolen mark on goods placed in an ally's storage, matching own storage (#4715).
- Stopped switched-off hydroponic farms from growing or drawing power (#4791), and gave indoor farms full yield in mod-enclosed interiors.
- Made rented beds charge visitors and pay their owner (#4790), and kept bought slaves laid in a bed in the world when leaving (#4759).
- Let medics playing dead repair and splint themselves with Robotics and Splint Rigging (#4802), and kept robotic limbs scaling past level 100 (#4762).
- Fixed charging fighters circling each other (#4828), kept promoted squad successors from inheriting leader dialogue, and kept NPCs storing goods only in their own faction's storage (#4836).
- Let all selected characters work on an ordered lockpick and showed Lockpicking as their active goal instead of idle.
- Preserved building contents saved in an adjacent zone (#4756), removed empty outposts on load (#4840), and kept worked rocks bound to their outpost across renumbering.
- Stopped limb-less starts from bleeding after changing race in the character editor (#4807).
- Kept UI mouse clicks on the physical mouse buttons regardless of the Select key binding (#4280, #4323).

### Interface, graphics, and performance

- Fixed map outlines for newly discovered places (#4796), scrolling Crafting tab descriptions (#4842), three-digit stat modifiers overlapping values (#4843), and pre-load messages persisting after load (#4758).
- Updated the item color drop button to reflect and track faction colors (#4757), removed Robotics training hints to match the original (#4755), kept the building Remove button clear of gizmo handles, and switched inventory and trader windows to the slim scrollbar in Meitou UI.
- Kept hair untouched under headgear that does not hide it (#4521) and fitted hair under hats modded to show it.
- Respected start delays on sounds and sound containers (#4768), and translated remaining settings, character-trade, replay, and inspector strings (#4683).
- Reduced CPU and GPU overhead for HUD atlases, traced grass and shadows, character meshes and materials, sleeping ragdolls, and medic target scoring (#3955).

### Modding

- Added town claims so code mods can assign a placed town a new owner and squads, growing its radius with its buildings like an outpost.

## v0.61.0

### Multiplayer and dedicated servers

- Added `--release-normal-seconds` (`releaseNormalSeconds`) to release idle 1x speed votes after a timeout (#4161), and `--hide-speed-voters` (`hideSpeedVoters`) so only admins see who votes for a speed.
- Allowed faction leaders to invite players and assign squad control.
- Added timed mutes and persisted offline player names and IPs for moderation.
- Added a Hub restoration tab to the dedicated server admin dashboard, and updated resolved Discord ticket embeds to green with the reply.
- Accepted Slaver Bosses for Noble title donations, and clarified the Restart confirmation for shared vs solo factions.
- Gave players joining a server unique-start characters (#4621), showed modded character portraits (#4636), and numbered duplicate player names (#4672).

### Gameplay and controls

- Improved group travel with better long-range routes, smarter group routing, and stability fixes (#4649).
- Matched melee, animal, armour, ranged, root-motion, and medical combat parity with original Kenshi (#4678).
- Made group fighters take turns attacking (#4712) and kept fighters with Block enabled standing ground (#4595), matching the original.
- Kept raids outside player bases with an optional outer-gate fix (#4658), and required gates for passing town assaults and occupations (#4610, #4648).
- Made farm operators claim well water before fetching (#4501) and harvest ripe or dead crops before looking for water (#4650).
- Stopped idle orders from sending characters walking (#4659), kept remaining queued orders when one cannot run (#4653), and resumed pick-up orders if the target wakes up (#4663).
- Matched original Stealth XP near neutrals (#4674), squads seeing into towns (#4534), singleplayer visibility (#4550), patrol leaders moving out (#4528), and steep river bank boundaries (#4591).
- Kept prisoner pole locks on nest poles (#4628), replaced wiped-out nests on load (#4539), stopped fogman-pole rescues from marking captives escaped (#4655), and kept player-freed slaves out of cages (#4692).
- Prevented carry chains during lifts (#4573), improved guard arrest handling under the optional arrest lift fix (#4572), and stopped guards hauling bodies into their own home (#4626).
- Fixed research through walls on untagged benches (#4605), `IN_MY_BUILDING` dialogue checks (#4461), blank-interior house sales, huts inside larger houses (#4594), stock building lamps (#4640), and build ghost depth on floors (#4559).
- Stopped dead player squad members from keeping zones loaded (#4709), kept normal goods under multiplied shop stock (#4704), and let loot respawn refill shops whose traders are gone (#4703).

### Interface, graphics, and performance

- Added a **Hide completed** filter and visible research costs (#4511), and improved completed and blocked status legibility on research cards (#4682).
- Kept item comparisons in a fixed order and added Shift-to-compare (#4531).
- Folded settings search results into Meitou and Mods groups (#4505), followed the Speed units setting for wind speeds (#4448), and clarified settings descriptions and in-game refill/restock times.
- Fixed look presets saving non-tier settings (#4631), item card readability on dark mod UIs (#4676), selecting the first Custom Start supply (#4630), Christmas lights covering the speed tag (#4639), and missing Visual C++ runtime messages (#4657).
- Fixed loading screens stalling on slow-frame machines (#4705), portraits and character editor texture loading (#4698), hair hidden under CrownOrHood headgear (#4521), and untranslated UI strings and `.po` mojibake (#4683).
- Improved full-body IK so a turning character's hips trail behind the chest over planted feet (#4622).
- Fixed PBR metallic reflections and MEWA lighting (#4588), smoothed traced-sun light shaft movement (#4633), and fixed caustics, gear sway, floor blood, curved GI, backlit grass, interior wetness, and farm shadows (#4651).
- Reduced water shader texture fetches (#4398) and overlapping fog volume cost (#4629), and moved PNG screenshot writes off the frame thread (#4623).
- Lowered the High preset's ground relief quality on Vulkan and Metal (#4403).
- Improved Metal and macOS support: sky transitions, Faithful title stage, mod hooks, battle mode, GPU timestamps, 8192 bindless textures, and memoryless MSAA (#4378, #4379, #4386, #4394).
- Optimized Metal rendering and loading: shader precompilation under the loading screen, Reversed-Z, terrain Early-Z, merged GTAO, MetalFX/TAA LOD bias, and startup stall fixes (#4369, #4410, #4422, #4442, #4444).
- Fell back to the system FreeType library on Linux architectures without a bundled copy (#4598).
- Fixed a navigation mesh memory leak in cached road exits (#4656) and reduced simulation tick latency, collision overhead, and recurring allocations (#4549, #4566, #4632).

### Modding

- Added town-takeover, unloaded platoon, and body placement hooks for code mods (#4701).
- Allowed code mods to add tutorials to the Tutorials window (#4675).
- Allowed code mods to restrict an item to specific bags, containers, and storages (#4608).
- Exposed town and camp machine menus to `AddMenuVerbs` (#4468).

## v0.60.0

### Multiplayer and dedicated servers

- Added `--vendor-stock-mult` (`vendorStockMult`, default `1`, 0.1-10) to scale NPC vendor shop stock amounts.
- Added an admin-only right-click hold context menu on the world map with Move Here and Teleport (Admin only).
- Added optional Discord and Ko-fi community link buttons to the server MOTD, placed in the titlebar in Meitou UI (protocol 165).
- Logged F10 level-editor player building removals to server admin history and log, and noted singleplayer-only editor tools on servers (#4560).
- Reserved the Hub's full expansion area from tier zero on Clans restoration servers.
- Respawned Shinobi Thieves bosses and shop service posts under vendor respawn, and recovered town thieves, slavers, warriors, and household slaves (#4486).
- Kept multiplayer wild patrols closer to their spawn with a soft two-sector preference.
- Stopped finished attacks from keeping a logged-off player's body in the world (#4513).
- Shortened large faction name tags to three player names and a count (#4524).

### Gameplay and controls

- Added optional fixes for medics sharing out patients (#4338), Fogmen using prisoner poles across faction nests (#4253), and smart output hauling (#4367).
- Made player shop counters process exchanges and orders while paused, notice moved goods, offer empty backpacks, and block players still in creation (#4485, #4578).
- Made squads following another squad's member keep their own formation shape behind it (#4342).
- Matched combat targeting and path-chase stance with original Kenshi (#4469), and let closing crossbowmen see far ground behind their target (#4533).
- Fixed workers putting carried inputs into their machine before fetching more (#4436), carrying large finished weapons on their back (#4450), and dropping ground seeds inside machines (#4464).
- Fixed paused machine totals (#4437), armor storage accepting only armor (#4460), crafted items keeping distinct mod tags in separate stacks (#4454), and shop signs only appearing on completed counters (#4278).
- Fixed Robotics repairing a character's robotic limbs (#4567), tents blocking acid rain (#4529), slave traders shackling only on their own floor (#4564), and downed animals not being butchered when opening their inventory (#4495).
- Fixed walkers stuck beside tiny navmesh gaps (#4577) or pushed off stair rims (#4420, #4464), downed characters teleported in debug mode getting up in place (#4475), and sleeping ragdolls freezing on the ground (#4271).
- Fixed deleted towns blocking building (#4562), usable camp stools, dummies, and turrets (#4535), houseless camps and bar squad counts (#4274), freed prisoners of moved nests (#4554), and surviving members kept on squad regeneration.
- Fixed bounty guards jailing prisoners home past overlapping outposts, homeless squad dialogue homes (#4456), ended campaigns whose target base is gone, and full-inventory swap drops counting as taken.
- Fixed key bindings preserved across startup migrations (#4312), keys bound to Select or Command acting as clicks (#4518), and F showing the focused character's floor (#4527).

### Interface, graphics, and performance

- Added an **Outline tint** setting to toggle object fill tinting separately from hover and selection outlines (#4350), and a switch for the distant Ashland Skylink (#4168).
- Preserved quality-level draw distances when toggling Draw distances or Shadows (#4309).
- Showed portraits, factions, and stats when selecting prisoners for bail (#4026), and added the Swimming level to Stats & Vitals (#4551).
- Fixed Faithful UI shop stock, trade access, and job reach buttons (#4504), kept the Hub contributions button under open windows (#4497), and closed the squad's building when returning to the title screen.
- Fixed crossbows hidden on hips and backs (#4503), turret lamps pointing along the gun (#4561), outlines clipping at screen edges (#4447), and interior ground cutaways round corners.
- Fixed cloud occlusion, object LOD ray-traced self-shadowing, overlapping fog volumes (#4463), PBR mask AO in lighting hooks (#4385), and map features inheriting foliage materials (#4499).
- Reduced grass and terrain VRAM usage, restored visible texture detail first (#4478), halved finest light-cache traces, and stopped flickering lamps from resetting indirect light (#4459).
- Prevented a full disk from crashing the game through its log file.

### Modding

- Logged deprecated game API usage per code mod at load time (#4401).

## v0.59.2

### Clans progression and Titles

- Added client-side prediction for free title toggles in `/titles` while keeping server `ProgressionView` refreshes once per UTC second.
- Added `(i)` info tooltips explaining CPU Unit inventory checks, raid defense rules, bounty turn-ins, and live leader delivery progress in `/titles`.
- Restricted Inquisitor to Humans only (Greenlander or Scorchlander) with no fitted prosthetics in the living clan.
- Added >50,000 Cats bounty deliveries to each faction leader for Inquisitor, Noble, and Unbroken via the new Deliver button.
- Required delivering both High Lord Phoenix and Emperor Tengu alive to Esata the Stone Golem for Unbroken, tracked individually.

### Gameplay and controls

- Matched multi-attacker combat parity with original Kenshi (#4462).

### Multiplayer and dedicated servers

- Added `grantadmin` and `revokeadmin` commands, RCON/control support, database persistence, and players-window controls with `[admin]` badges.
- Widened the `#` column in the in-game admin ticket browser so ticket numbers fit.

## v0.59.1

### Interface

- Fixed Hub contributions, Titles, the character import dialog, and the join queue ignoring mouse, scroll, and keyboard input in the native Meitou UI.

## v0.59.0

### Clans progression and Hub

- Added a native Meitou Hub restoration window and a Hub world map badge.
- Added chat channel creation UI, a top-bar titles button, a cancellable `/titles` dialog, and Close/Esc support in the admin `/titles` menu.

### Multiplayer and dedicated servers

- Masked characters carried by sneaking characters from zone replication while keeping carried player characters visible to their own side.
- Synced traded character gear changes live and flashed the trade window on updates.
- Added a ticket browser to the in-game admin ticket menu.
- Raised the host character list cap to 8192 and sent connected players first.
- Followed listed servers' DNS names over a single compressed server-list connection, cancelled direct probes on gateway replies, and cleaned up stale gateway mappings (#4415).
- Named the crossbow in crossbow shot sounds played on multiplayer clients (#4408).
- Kept corpse, bounty, shop stock, and stored squad ages accurate when the tick length changes.

### Gameplay and controls

- Laid sleeping animals down in beds, kept them lying after loading or streaming into view, and let them leave any bed immediately (#4419).
- Made fighters wait after a swing that was cut short, matching the original (#4438).
- Made caravans and raids jog to outposts (#4424) and reach outposts without a gate (#4414), matching the original.
- Made captors and guards jog to a cage or pole with their prisoner (#4253, #4391).
- Made raiders with free hands bandage captives carried home (#4238).
- Kept bleeding characters with negative blood on their feet after loading, matching the original (#4363).
- Let a new squad's last created member decide its starting money, matching the original (#4364).
- Measured whether a squad is intact against its template's starting size (#4392).
- Cleared a travelling squad's stale route on unload and handed on its leader's road (#4395).
- Fixed walking to, opening, and lockpicking stacked, obstructed, or node-less containers on their own floor (#4383, #4406, #4416).
- Prevented X11 window managers from taking Alt-clicks on world objects (#4417).
- Preserved crafting bill groups when rock claims leave counted stock in place.

### Interface, graphics, and performance

- Fixed PBR normal space, AO, cloth sheen, and standalone DLAA motion vectors, and added native tone curve and colour grading controls (#4428).
- Turned turret lamps with their guns (#4396).
- Loaded towns and plants within held video memory when VRAM is full and left the loading screen after five seconds.
- Hung Christmas lights only on drawn buildings and built foliage culling work lists from the view's own LODs.
- Noted in the FSR hint that it can cost more than it saves on integrated graphics (#4375).
- Loaded the shipped GLFW library before a system one on Linux (#4269).
- Reduced navigation, replication snapshot, dialogue, save, and shop stock check overhead.

### Modding

- Added status effect change observers for code mods, with safe status effect changes during observer callbacks and parallel phases (#4446, #4452).

## v0.58.0

### Clans progression and Hub

- Added travel, weapon, armour, and ranger shops to Hub restoration tiers and showed merchant totals by tier.
- Opened one large bar per Hub tier with a resident bartender, beds, and a dedicated menu.

### Multiplayer and dedicated servers

- Added `--start-stats` (`startStats`) server option to set or roll starting character stats for new players (#4330).
- Added `--combat-data` (`combatData`) dedicated server option to record anonymous player combat and loot events to CSV (#4320).
- Kept a faction owner's own squad in the world while the owner plays (#4339).
- Closed chests rented to a tenant to their landlord (#4263).
- Left offline allies who are out of the world off the map (#4237).
- Showed current town ownership on clients' world maps (#4358).
- Stopped dead bodies from continuing to bleed on multiplayer clients (#4281).
- Made squad control row captions readable in the Overview Squads tab.

### Gameplay and controls

- Counted goods carried by bench workers toward crafting stock bills (#4316).
- Allowed carried, knocked-out, and imprisoned characters to take items from open containers again (#4377).
- Stopped rescuers from picking up an ally who attacked their squad when no bed will take them.
- Spawned recreated town squads inside their home instead of on its roof, and placed residents of node-less houses inside (#4334).
- Allowed allies through locked doors and gates open to them (#4252, #4332), and stopped work from resuming behind another's locked door (#4290).
- Let bought slaves leave their pen (#4344) and moved player slaves to work and cages at their own speed setting (#4356).
- Kept expired bar recruits while a player is nearby, and kept mercenaries permanently (#4258).
- Left townspeople working in far buildings of their town (#4336).
- Gave loaded saves fresh rolls for retryable chances (#4307).
- Saved level editor edits over prior mod state and restored them in the next world (#4341).
- Kept cleared stolen marks cleared after loading (#4331) and made stolen marks follow the robbed character's faction (#4310).
- Let builders construct unreachable wall-top sites from the wall's foot (#4352) and gave snapped buildings their mount's floor (#4270).
- Let workers operate outdoor machines from the ground regardless of height (#4289) and fetch wall-side items from their own room (#4272).
- Let one-legged characters get out of bed on orders (#4313) and stopped training away from training dummies (#4293).
- Made formation dragging follow the Command mouse binding and kept toggle-highlight active while its key is held (#4357).
- Named the missing cost on locked technology buttons (#4256).

### Interface, graphics, and performance

- Showed the FSR 4 variant alongside the other upscaler options on the Display settings page.
- Showed map outpost filters only when another faction can own outposts (#4277) and initialized newly shown skill bars at their current value (#4276).
- Lit the ground inside the open Metal Warehouse as outdoors (#4221) and left blood drops instead of smears behind bleeding walkers (#4244).
- Showed the actual parts of placed building ghosts (#4284) and clipped ghost outlines at the ground and water surface (#4295).
- Let small building parts draw further with higher draw distances (#4308) and excluded landmark distance from Faithful draw distances (#4287).
- Pre-built terrain and distant foliage pipelines before wide battle views, parallelized ragdoll physics and traced object gathering, and reduced tick and rendering overhead.

### Modding

- Added `ConstructionSystem.PlacePublicSites` for placing unowned public buildings inside NPC towns (#4324).
- Exposed read-only `KenshiDataDir` on `ModContext` and `ModHostOptions` (#4326).
- Added read-only `ModContext.AddTelemetryProvider` and bounded `ModHost.CollectTelemetryJson` aggregator (#4325).

## v0.57.0

### Clans progression and Hub

- Added configurable Clans Hub restoration (`clanProgression`, `hubRestoration`, `hubCosts`) with 5 tiers and a `/hub` dialog on both HUDs.
- Expanded Hub restoration to 200 sale homes, 300 guards, 60 civilian walkers, cliff-bounded valley streets, tier IV hill paths, and extra vendor cash.
- Added optional `adminHubTier` server switch (default off) for cycling Hub tiers in F10.
- Added daily faction chat badges (`/titles`) with SVG emblems, Veteran / Distinguished Veteran awards, hover descriptions, and F10 title controls.

### Multiplayer

- Kept resident shop squads near home for combat and first aid by default in Clans.
- Added player shop QoL, craft-to grade filter, tech barter, and persistent sparring.
- Added optional Cats wagers for sparring with fixed proposal baselines and refund handling (#4228).
- Allowed faction owners to exclude themselves from controlling a squad, sorting the viewer first with an explanation (#4249).
- Added a confirmation prompt before a solo player accepts a faction invitation.
- Unified player faction terminology and clarified Allies vs Coalitions.
- Explained slowest-vote counting and server overload in speed button tooltips (#4234).
- Updated newly selected characters' bars immediately on servers (#4227).
- Re-checked clan war rules when reaching goods, not only when the order is given (#4215).
- Held server gear and prosthetic updates for NPCs away from their squad until they return.
- Synced stuck job reasons, bed and cage floors, and mod town building changes to clients (#4233).
- Allowed admins to bypass the login queue and player limit.
- Made `vendorRespawn` configurable in game hours (default 12h).
- Added a Tickets tab to the web admin dashboard for viewing and replying to player tickets.
- Included player names and ticket text in Discord ticket alerts.
- Added 1x slowdown headroom and budget lines to the admin load dashboard.
- Added dedicated-server logging for Meitou-grade weapon holders.

### Dedicated servers and performance

- Added fixed 15 Hz dedicated server cadence (`slowshift: "always"`), up to 500 seats, loop profiling, and navigation budgets.
- Reserved a physical tick core on AMD Linux dedicated servers with `--pin-cores`.
- Skipped navmesh pre-bake on servers started from the Host game window (#4298).
- Preserved spawn town offers in seat snapshots.
- Improved server scaling via incremental building edits, parallel stock counts, indexed searches, budgeted sends, and memory aging (#4233, #4304).

### Gameplay and controls

- Added optional fix for town guards protecting resident shops.
- Added optional fix skipping the 3 s KO when removing a prosthetic leg.
- Made town guards without a free guard post patrol instead of going home (#4126).
- Made fogmen take prisoners to free poles and skip captives while the nest is full (#4202).
- Kept engineers working on their current site instead of switching mid-walk (#4217).
- Made raiders pick houses to ransack one by one until one has a way in.
- Resolved indoor furniture and turret outpost membership from the root house (#4306).
- Made workers, haulers, and townspeople walk through doors instead of working through walls (#4282, #4306).
- Hauled filled backpacks and item-listed storage as in the original (#4306).
- Picked shut doors and ruins by whichever collision the click hits first (#4306).
- Fixed pieces placed in town ruins: outside flag, repaired ruin standing state, and saving (#4306).
- Preserved repaired house prices, rebuild site city links, and residents' new homes across save/load (#4282).
- Kept all delivered materials when downgrading an upgrade site (#4212).
- Put stolen bags into jail chests whole with their contents (#4282).
- Stopped animals from passing through shut doors, locked or not (#4207).
- Gathered raids near outposts outside their walls (#4209).
- Focused the camera on the bed a character lies in instead of the nearest one (#4208).
- Gave guard-released prisoners an hour's pass and cleared their arrest grudge (#4233).
- Removed Alt + right-click take-all on downed characters (#4087).
- Selected research on single click and queued on double click or `+`.
- Added multi-faction selection (Shift-click, Ctrl-click, Ctrl+A) to the Faction Relations editor.

### Interface and graphics

- Added unified ORM sidecar and packed-mask PBR material pipeline with generalized channels, multi-suffix sidecars, and streaming (#4214, #4239).
- Hardened GI cache, resolve, and à-trous denoise against NaN/Inf propagation and eviction races, and fixed empty shadow cascades (#4220).
- Kept exterior parts (such as Storm House roofs) of interior buildings visible past the small-part draw distance cutoff.
- Freed the 48 MB item icon target when no icons are waiting.
- Routed clicks on Faithful UI notices to the notice instead of windows behind it (#4233).
- Applied town, power, shop sign, and furnace toggles while paused (#4233).
- Matched keybind overview styling to native settings and fixed translation and hover layout (#4241).
- Redrew the Contributors panel and fixed Ukrainian quotation marks for the game's fonts.

### macOS and Metal

- Fixed flipped impostor atlas rows when baking on Metal (#4242).
- Fixed Metal blit alignment, Rgba16 texel size, legacy fragment bindings, 2DArray dummies, RecordJob lifetime, and selective strict math (#4260).
- Fixed MetalGameLoop solo, multiplayer, photo mode, and save parity bugs (#4264).
- Fixed macOS Workshop fallback, Metal thumbnail cleanup, macOS high-budget memory guard, and snapshot disposal (#4268).

### Modding

- Added `PopulationSystem.DraftSquad` so code mods can draft wild squads as their own platoons (#4259).

## v0.56.0

### Multiplayer

- Added a verified shield badge and tooltip for the official Meitou Community Server in the server browser.
- Advertised verified DNS names in the server browser and kept favorites across server IP changes.
- Remembered dedicated server F10 admin logins across reconnects and restarts, and added a persistent F10 switch for blue admin chat names.
- Applied server squad caps in Clans mode and aligned the Host dialog squad cap row (#4041, #4200).
- Added outpost upkeep and offline upkeep options to the Server rules page (#3938).
- Fixed joining from the title screen sometimes being refused due to mismatched type ordering (#4189).
- Ignored names and translated texts when comparing code-mod data changes on join so players in different languages can play together (#4080).
- Showed a login queue full message when only the queue is full (#4102).
- Enforced max squad size on squad swaps, required clan leadership to list or unlist rentals, and kept shared clan treasury while offline members remain (#4204).
- Respected offline freeze on forced lock orders and cancelled queued or active dismantles when building ownership or lease changes (#4204).
- Restricted standing player inventory access and held-character handoffs to your own faction, blocked machine transfers on locked containers, and fixed trade/inventory overflow (#4199).
- Respawned missing police chiefs on dedicated servers instead of treating police stations as shops (#4180).
- Formatted new admin ticket Discord webhook alerts as embeds with in-game reply instructions.

### Gameplay and controls

- Kept Attack All orders active instead of dropping them on combat start (#4097).
- Allowed characters with Sit when idle enabled to use any free seat in their outpost, not only nearby ones (#4182).
- Made characters stop walking before picking their own shackles (#4160).
- Stood sneaking animals back up on recovery so they follow again (#4093).
- Stopped expiring escort contracts from restarting on their closing line (#4054).
- Kept paid plastic surgeon changes when either character walks away (#4155).
- Counted roaming town squads as town law enforcement while inside their town (#4184).
- Planned clan raid campaigns using the target clan's world states so raids spawn reliably (#4140).
- Gathered raids starting beside a player outpost clear of nearby towns (#4192).
- Aligned leaning turret aim and visuals along the same line (#4162).
- Continued hauling remaining items to the next matching machine or storage (#4040).
- Restricted town storage deposits and ruin finds to items on that storage's allowed list (#4169).
- Listed all usable allied benches in the crafting tab, accepted their orders, and counted indoor benches toward outpost crafting stock (#4024, #4163).
- Matched furniture in zone-border houses to the right house so it builds properly (#4175).
- Kept bought town houses standing after reload when an earlier town state had them ruined (#4088).
- Restored pre-v0.54.0 tier V wall and gate scale on load so existing walls leave no gaps (#4113).
- Allowed exterior building doors to lead inside even when their record names the wrong axis (#4099).
- Brought characters down onto a building's floor when hills protrude inside it (#4187).
- Allowed binding Alt to Highlight and Left Ctrl to Orbit on both Controls views (#4193).
- Played sounds, messages and floating text immediately while paused when instant replay is on (#4120).

### Level editor

- Added multiplayer map feature and fog volume support, axis modes, undo/redo, feature scaling, smooth GI-free ghosts, and nest-camp moves (#4130).
- Showed which `.mod` file defines or places a building in level editor tooltips (#4201).
- Showed accurate town range rings for edited towns (#4179).

### Interface and graphics

- Improved hybrid GI stability, soft lamp shadows and SSAO grazing-wall normals, and fixed Vulkan GI clear ordering and shutdown cleanup (#4198).
- Removed black model artifacts from tier V walls, gates and ramps (#4188).
- Filled portrait frames with original post-processing in dialogue, character editor and squad panels (#4109).
- Removed the unused Extras button from the main menu.
- Hid the menu bar and title bar in macOS native full screen and synced window state (#4185).
- Fell back to the install folder instead of crashing when saving screenshots to Pictures is blocked (#4086).
- Reported startup failures cleanly without crashing on exit, and prompted to update graphics drivers when no Vulkan GPU or driver is found (#4174).

## v0.55.1

- Fixed a Vulkan GPU device-lost crash on NVIDIA graphics cards when zooming out in terrain shading (#4114, #4123, #4142, #4151).

## v0.55.0

### Multiplayer

- Added an Admin help button beside Feedback with its own Interface toggle.
- Removed the global Trade chat channel.
- Underlined incoming whisper senders so clicking them starts a `/w` reply.
- Showed item icons in chat item link tooltips, allowed links while typing and stopped dragged items from dropping to the ground.

### Dedicated servers

- Excluded already-seated players from connection limits on unlimited servers.
- Allowed server loot respawns while players are inside, without overwriting containers someone currently has open (#4107).
- Reused compatible cached navmeshes while refreshing stale stamps, gave missing player navmeshes more tile workers and deferred background pre-bake while players wait.
- Reduced pathfinding and machine-search overhead by caching navmesh border polygons, reusing portal geometry during gate labelling and preserving machine indexes across rock claims and inn billing changes.

### Interface and graphics

- Added a HUD notice when a character is dormant while its zone navmesh rebuilds.
- Removed the unused Show world roads toggle from Interface settings.
- Re-enabled Vulkan `RobustBufferAccess` and `RobustImageAccess` for stability.

## v0.54.0

### Multiplayer

- Added private in-game admin tickets with optional Discord alerts and a Tinfist moderation relay.
- Added multiplayer chat channel shortcuts and private whispers.
- Added an optional separate audio output device for proximity voice chat and a slider to muffle proximity voice across building walls.
- Added a server join queue UI instead of a full-server error, and a 5-second countdown confirmation before restarting a clan.
- Capped clan outpost build buffers, resolved overlapping limits and showed nearby build restrictions.
- Separated pick-up request and faction buttons in the character context menu.
- Finished Co-op base-game parity, hid Clans UI in Co-op, marked base-game rules, continued hosted games from their own save and showed a clans game's own faction (#3972).
- Defaulted player-built beds to Ally use access, and kept carried squad mates on the carrier's shoulder when logging off (#4017).
- Targeted retaliation raids at the clan responsible for a unique NPC's capture or death, and scoped dialogue, campaign conditions, visits and cooldowns to the target clan.
- Announced raids to every clan defending a base (#3965) and noted when a frozen base's machine cannot be used because its owner is offline (#3934).
- Allowed visitors to walk out of a house frozen while its owner is offline (#3937).
- Tightened offline departure threat radius, indoor boundary and carried-enemy checks, and resolved saved carry links before departure.
- Asked for the server password after a mod switch and carried over an already-typed password (#3994).
- Tracked active crafting bills across multiplayer queue edits and stopped idle bench operators (#3960).
- Let customers fill buy orders from their backpack (#3947) and let counter buys and barter trades equip into free weapon and bag slots (#4045).

### Dedicated servers

- Added `--logout-near-enemies` to limit how long a nearby enemy keeps a logged-off character in the world (#4047).
- Limited server raids, protected offline clans by default and added raid administration and cleanup.
- Adapted wild patrol spawn clearance on crowded multiplayer servers.
- Reclaimed houses and removed buildings on permanent ban, and added RCON `rebind` and `clan add` commands for account recovery (#4052).
- Migrated server tickets, moderation, rule acceptances and chat channels to SQLite.
- Hardened service proxy trust and resource limits, multiplayer admission and replica event handling.
- Optimized high-population server ticks, capture, replication encode, AI searches, machine permissions, power sharing (#3961) and failed A* search pruning.
- Brought back slave traders when respawning vendors (#3979).

### Gameplay, AI and world

- Added replay recording, live rewind, a replay gallery and a Photo Mode card layout (#4071).
- Kept player groups together during travel with shared routes, waiting for slow members and equal acceleration (#3980).
- Added optional **Fixes** settings to skip captured leaders when gathering raids (#4000), skip unfitting leftovers when emptying a full bench (#3932) and keep player dogs near their squad obeying Hold (#3935).
- Built a town's ground before rebuilds so its people and containers appear (#3968), kept walkers at unloaded land borders on their order and stopped long walks from reversing at dead ends (#3848, #3878, #3929, #3949).
- Gave a replaced town the buildings of its new faction (#3959), gave town house buyers earlier owners' furniture (#3986) and cleared leftover furniture properly (#4083).
- Listed all owned town houses right after a load (#3867) and took building collision from the compiled file when it differs, joining deep doors (#4004).
- Scaled tier V defensive walls and gates to match tiers III and IV (#4050).
- Allowed sparring while carrying a character, fixed hit-reaction stumbles while carrying and stopped crafting XP on empty benches (#4094).
- Let benches craft every researched weapon model regardless of tech level (#3956), let workers fetch water in town (#3847) and fetch machine inputs before walking empty-handed (#4038).
- Fixed Stealth KO click bursts (#3719), standing up immediately when stealth turns off (#3877) and treating stray swings that hit you as hostile.
- Kept squad mates in senses when crowded by enemies (#3950), held characters on Hold until enemies close in (#3995) and stopped guards chasing outside their town (#3985).
- Fixed bounty guards putting lifted targets back down (#4032), predators failing to flee rising meals (#3948) and animals making sounds while paused (#3915).
- Fixed freed slaves offering to join while still in danger (#3898) or staying behind without a squad (#3911), kept nest captives on poles on nest rebuild (#3970) and stopped homeless NPCs locking bars (#3962).
- Opened locked player houses for returning owners while keeping locked-in characters inside, and made characters scream when eaten awake or in a cage (#3886).
- Fenced wild-squad loot at its real chance at bars past town radius (#3990) and kept slow looping poses playing smoothly between ticks (#3885).
- Applied F10 **Heal** and **Heal fully** to all selected characters.

### Interface and localisation

- Added interface scaling support to the classic UI (HUD panels, outpost panel, tips and ESC menu) (#4037).
- Added a **Highlight toggles** setting (#3983) and named items under the cursor without Alt while letting clicks target them (#3987).
- Always showed own-faction outposts on the map and persisted map filters (#3964).
- Enlarged Meitou dialogue portraits to match Faithful UI (#3901) and fixed Meitou HUD portrait overlays (#4083).
- Kept emoji colours in dark-ink UI text such as server announcements and notices, and moved the video memory warning clear of chat channel tabs (#4070).
- Drew the PAUSED bar and area names in the language's banner font (#3902), translated storage Max Capacity with line wrapping (#3861), showed `[Unique]` on general items only (#3981) and opened the clicked classic tab when earlier tabs are hidden.

### Graphics and performance

- Supported live HDR10 with frame generation and defaulted to FSR 4 on supported cards (#3963).
- Sped up large battles on CPU and GPU, cut battle tick spikes and reduced low-end GPU shader, render-target and startup VRAM usage.
- Optimized foliage mesh draws and LODs (#4049), improved impostor transitions and GI shading with per-group impostor toggles (#4039), and optimized TracedSun with GI bounce reuse (#4077).
- Raised GI TLAS budgets for far objects and large rocks, and fixed a GI foliage crash in large outposts (#4083), fast time-of-day GI artifacts and lamp light/shadow leaks (#4068, #4089).
- Fixed distant cliff texture pop-in (#4079), stretched puddle reflections on sloped terrain (#4023), cloudy eye rendering (#4057), black meshes with BC5 normal maps (#4089) and terrain blending under simple shading (#3997).
- Prevented audio mixer starvation on exit.

### Stability and modding

- Disabled hardware-enforced stack protection (CET) on Windows builds so the game starts on older Windows versions (#2928).
- Preserved unreadable mod save files across subsequent saves (#4072).
- Released characters held by a code mod when the mod stops (#3971).

## v0.53.0

### Multiplayer

- Added a separate global Trade chat channel alongside Global, Local, Faction and Coalition.
- Added a red PvP zone overlay and filter to the Meitou UI map.
- Added machine translation for multiplayer chat via LibreTranslate, Google or Azure, with personal service support, daily limits and server fallback (#3903, #3927).
- Added drag-and-drop item links to multiplayer chat with hover tooltips and scroll pause.
- Replaced the server allowlist with an optional join password.
- Disabled house caps and Clans server defaults in Co-op, and reworked the Host rules screen.
- Expired all dropped items after 24 hours on multiplayer servers.
- Prevented repeat multiplayer bounty payouts after release and recapture (#3920).
- Kept clans whose names differ only by case or slashes in separate platoon files to prevent squad duplication on reload (#3872, #3914).

### Dedicated servers

- Added a server login queue, join pacing, keyframe cap and reconnect jitter (#3879).
- Reduced server tick and replication costs with parallel job checks, spatial indexes and shared snapshots.
- Refreshed compatible older navmeshes gradually while keeping zones playable, prioritized occupied rebuilds (#3919) and sped up enclosure rays.
- Added the `clearitems` admin command for RCON, dev console and the F10 menu.
- Allowed servers to enforce code mod settings for every player, with live changes by host and admins (#3921).

### Gameplay, AI and world

- Added crafting bills (fixed amount or until in stock) with grouped outpost stations, station search, recipe icons, previews and details (#3896).
- Kept bar building records intact against housemate squads and repaired affected older saves (#3447).
- Respected **Pause on Load** for saves started with `--load` and `--continue` (#3917, #3922).

### Interface and localisation

- Added machine translation of shown game text through LibreTranslate, Google or Azure, with failure notices and automatic stop after six failures (#3903, #3927).

### Graphics and macOS

- Honored `MEITOU_DLSS=0` in `Streamline.TryInit` on Windows.
- Metal: kept released texture views alive until the draw frame completes (#3904).

### Modding

- Added modding APIs for map lines, ground marks and hiding the interface (#3912).
- Sped up and shared generated mesh levels across identical meshes, stopping code-mod models from keeping the CPU busy on redraw (#3931).

## v0.52.0

### Multiplayer

- Uncapped default client and UDP connection limits (`0` = no limit), lifting the 256-client ceiling.
- Disabled site and dropped-item expiry in co-op.
- Prisoners no longer keep an offline player's characters loaded in the world (#3766).
- Judged dialogue checks by the talking player's own alliances (#3711).
- Told players why a second restart request is refused (#3739).

### Dedicated servers

- Localised the server admin dashboard in all 11 built-in client languages (including chat stats strings).
- Added player chat line and character counts to server stats and the admin dashboard.
- Limited servers to 100 queued orders per character and one waiting move per player, ignoring refused orders and pruning old ones quickly.

### Gameplay, AI and world

- Wounded player animals stay in the bed they were laid in until healed, ordered or attacked (#3844).
- Unique weapons now receive the maker chosen by the original game (#3834).
- Caged prisoners no longer count as nearby enemies (#3838).
- Attackers now break into locked houses instead of dropping their target, and door bashers pulled to another task keep its walk.
- Fixed residents around shut gates, own-gate opening, door-post guards and bought/sold houses (#3703, #3738, #3803, #3830).
- Swapped buildings by their town's faction (#3781) and refreshed slave work towns every tick (#3759).
- Verified stored fight targets still match the same character before acting on them.
- Homeless caravans keep their destination town across saves (#3673), and saves include squads that arrived on the save tick.
- Weather now reads where the camera looks (#3763, #3791) and applies its wind immediately on change (#3661).

### Graphics and audio

- Fixed overly shiny/oily skin by softening gloss above 0.5 as the original does and skipping upscaler sharpening on reflections (#3841).
- Plants wait for their textures before drawing so they do not appear white (#3846).
- Allowed textures to grow back after temporary video memory pressure (#3763, #3785).
- Shaded reflection sky and fog only where water samples it (#3831), and stopped river scum striping at biome borders (#3788).
- Drew global weather effects once at the camera centre (#3661) and stopped waiting on the loading screen for grass with no room (#3823).
- Showed the focused character's interior floor consistently (#3812) and faded out sounds that stop while audible (#3822).

### Interface and controls

- Improved keybind overview assignment, search, dropdown layout and filtering, with `!` for deliberately shared mod bindings.
- Matched the character editor **HAIR** tab to the original: playable hairs, dimmed single choice, hidden for hairless races, kept on reset.
- Multi-item storage shows its own heading without capacity (#3839); single-item storage shares capacity with build UI without false full warnings.
- Named the navmesh view on screen and kept `Ctrl+Shift+F11` from interfering with it (#3722).

### macOS

- Switched Apple silicon Macs to Metal and Intel Macs to Vulkan with a shared Mac window, dropped the renderer choice and fixed MoltenVK handling.
- Moved Apple silicon users to ARM builds and skipped Dock progress and background pacing on non-Mac platforms.

### Modding

- Added `IBedRestFilter` so code mods can keep a player's animal resting in bed.
- Routed clicks over a mod window to that window instead of the Meitou HUD underneath, while keeping Meitou HUD windows active over mod popups.
- Undressed characters when a mod script removes a worn item, and logged missing worn-item model files with the mods that changed them (#3783).
- Stopped saving squads permanently moved out of their house by a code mod, and counted roof posts as part of their house.

## v0.51.0

### Multiplayer

- Added client-side prediction when opening dialogue and trade windows.
- Added four-tier **Access** settings to player-built beds, and persisted gate and building entry access tiers across restarts.
- Added `--no-offline-break-ins` (default on) to stop NPCs from breaking into offline factions' bases.
- Refined multiplayer player tags with multi-player faction tags, range fade and a **Player tag dots** slider (defaulting above 20 characters).
- Raised default outpost upkeep 2.5x (250/500/1000/2000 cats) and town property upkeep to 2%, charged only while online (noted in Clans guide and Plots).
- Lowered default `--max-houses-per-town` to 1 house per town per faction.
- Pinned market item names now show in a Map tab card, with a blue outpost tint and icon-grid map market tooltip for all player towns.
- Added an All / For sale / Buy orders toggle to the Market browser footer.
- Shop counters sort listings and items A-Z, default quality to Exact, show item grade/tooltip (#3825) and count sales by resolved price key.
- Player shops banner now shows a 5-item row with hover shop name tags.
- Enlarged server announcement text and added a clickable Kenshi Wiki section link to Clans loading slides.

### Dedicated servers

- Added `--offline-upkeep`, `--no-offline-rent`, `--rent-grace-hours` (default 24h) and `--real-day-billing` for upkeep and rent control.
- Added `--bar-recruit-despawn` (default 48 game hours) to cycle unhired generic bar recruits (#3827).
- Added RCON `tell`/`whisper` for private server messages and `reclaim --now` to skip notice and finish pending town reclaims.
- Added save archive download and upload endpoints to the admin dashboard.
- Reduced stalls by counting clan characters in one pass in RCON `clans` and the economy monitor, and pruning gate labelling searches.
- Skipped automatic NPC prosthetics for The Holy Nation.
- Fixed resident home buildings keeping stale roam flags and pulled regenerating boss stand-ins back to their home town.

### Gameplay, AI and world

- Added the optional **Prosthetic unarmed damage bonus** fix (on by default) applying fitted limb unarmed bonuses to martial arts.
- Kept combat steering off walls so sparring fighters cannot phase through them.
- Kept swimming humans at the water surface using head height.
- Fixed barter trading away worn gear not refreshing the character's fighter state and look (#3721).
- Fixed a crash when a finishing swing is cut after its target is removed (#3793).
- Kept dismissed characters' squads persistent in every later save.
- Enabled the F10 debug menu by default again.

### Interface and controls

- Added a **Reset controls** button to the Controls settings page.
- Added a once-per-session confirmation before deleting in build mode (#3824).
- Widened the Research tech tree view and allowed single-click queueing of available research.
- Desaturated and crossed out known maps and blueprints in Meitou UI, with framed unlock icons capped to inventory cell count.
- Showed **Import Game** on the Meitou main menu when Faithful UI is active (#3682).

### Modding

- Preserved code-mod item marks in container JSON saves (#3815).

## v0.50.0

### Multiplayer

- Added contested sneaking: player characters now spot rival clan sneakers using NPC stealth rules (view cone, light, posture and perception).
- Added configurable daily outpost upkeep by tier, itemized alongside town house upkeep in Plots, plus clan outpost counts and raid strength.
- Extended multiplayer expiry to standalone furniture at 72 game hours with UI warnings and countdowns.
- Local multiplayer raids now default on in Clans, spawning outside targeted outposts with forces scaled by outpost count or target tier.
- Open War hostile acts now require an active war, with a new `--no-offline-war` server option.
- Added settable 3-letter faction tags, crowd-adaptive multiplayer nameplates with coloured faction labels and Local chat bubbles inside interiors.
- `/ignore` now persists per server across restarts (muting chat and proximity voice by name), with Ignore/Unignore buttons in both Players windows (#3750).
- Server hosts can now change world settings while playing. Both server browsers sort by player count descending by default.
- Consolidated the Clans guide to 8 slides with a new Outposts, Upkeep & Expiry slide, expanded Server rules card and Ukrainian font quotation marks.
- Show Clans `/motd` guide slides in the bottom-right of the Meitou multiplayer loading screen.
- Fixed multiplayer characters micro-teleporting forward on move orders and item pickups (#3741, #3732).
- Fixed multiplayer stolen marks not clearing during storage transfers and trading/storage reach being restricted for non-host factions (#3786, #3744).
- Market distances now display in metres instead of raw world units.
- Clients with large views no longer receive repeated full-view resends when their send queue fills. Feedback saves strip player IDs from clan members and map pins.
- Ground item pickup sounds now play only for the picking character's faction.

### Dedicated servers

- Added `--abandoned-building-dismantle` for inactive solo factions (enabled by default at 7 days) and `--sparring-xp` (defaulting to 0.5x).
- Added bulk RCON `dismantle` with refunded ingredients placed in a claimable faction stash and login notification banner.
- Automatically restore missing NPC shop squads, replenish shop guards and fix Occupied status for housemates. Changed default civilian respawn to 8 game hours.
- Cut autosave freezes on large clan servers and reduced server tick/network cost across AI searches, caged patient lookups, leave warnings and property scans.
- Added a map marker name filter and economy metric tooltips to the admin dashboard.

### Gameplay, AI and world

- Added live world settings for bed and bedroll healing rates.
- Fixed new-game saves losing faction relation changes (#3679) and escaped slaves' squads loading from stale saved positions (#3790).
- Prioritized missing navmesh builds under player characters so route requests do not freeze fights, and avoided road U-turns before junctions.
- Fixed NPC medic passes and KO arrest booking so guards cage and heal wounded prisoners and slaves.
- Fixed guards softlocking when confiscating stolen swords (#3771) and characters haul-stealing loose items from foreign city buildings (#3756).
- Fixed bleeding animals being unhealable from stump blood loss (#3753), dragged beak things dying in cages (#3765) and player animals getting stuck in beds (#3724).
- Fixed legless NPCs crawling out of bed or standing up when attacked (#3692) and mercenaries placing slave traders into player beds (#3716).
- Fixed stealth knockout positioning behind targets and stacked clicks restarting the swing (#3719).
- Fixed players being unable to use public campfires (#3737) and build gizmos causing buildings and furniture to float when dragged (#3746).
- Fixed storage chest UI and stack limits for Cactus, Hemp and multi-item modded containers (#3698).
- Fixed Seto recruitment and interjection dialogue closing early (#3769), robot-only replies showing for organic talkers (#1468) and `DC_IN_MY_BUILDING` checks (#3760).
- Fixed bonedogs ignoring Hold and sprinting across the map while playing limbs (#3726).
- Fixed camera lock on sleeping characters centering on the side node instead of the bed (#3731).

### Interface and controls

- Left Inspector height can now be resized in HUD Edit Mode, staying on screen and resizable with nothing selected.
- Reduced world map per-frame overhead and added outpost tier filters (defaulting to Tier 3). Hid multiplayer rent and status UI on Plots in singleplayer.
- Added storage size and max capacity to the Meitou build window (#3675) and fixed Alt highlight marking neutrals hostile while sneaking (#3709).
- Disabled the F10 debug menu by default (enable via **Debug menu** in Advanced settings) and made the dev console toggle rebindable/unbindable (#3754, #3740).
- Made the feedback button movable, scalable and toggleable in HUD Edit Mode (#3714), and added a runtime **Blood** toggle in Gameplay settings (#3789).
- Feedback now opens created GitHub issue links and tracks your submissions in a scrollable main-menu activity dialog.
- `--texture-quality` and Metal `--low-end` launch flags no longer overwrite saved settings. The launcher scans playthrough subfolders for the newest save (#3761).

### Graphics and performance

- Added a Simulation downshift (Slowshift) setting enabled on Medium and below, and capped tick-ahead wall time (#2826).
- Fixed frame times growing linearly while paused or on the main menu (#3808).
- Presented FPS now displays as plain FPS when frame generation is enabled.
- Fixed ground-blend seams, Hybrid GI blotches on terrain fillets and Ancient Lab upper-floor lighting (#3787).
- Fixed a Metal first-frame crash by using half precision for terrain layer colours (#3780), and reset temporal history on editor cuts with NaN guards (#3668).
- Fixed severed limbs vanishing when blood decals are disabled (#3789), choppy blood pooling (#3751) and missing blood pools on interior floors and gate platforms (#3676).
- Fixed faction colour resets painting items like the Thief's Backpack tan instead of their record colour (#3702) and Dark Leather Turtleneck female texture fallback (#3707).

### Modding

- Added emissive material support to character items and surface hooks (#2837).
- Added `CharacterCold.ContestedSneak` so code mods can make NPCs sneak past player characters under NPC stealth rules.
- Mods can now add loading screen tips via `tips.txt` when Mod Loading Screens is enabled (#3420).
- Fixed modded sleep and imprisoned animation transitions failing when mods add or replace bed animations (#3735).
- Code mods now receive `AddFrame` callbacks while the character editor is open on Vulkan and `--no-gpu` (#3809).

## v0.49.1

- Fixed a Vulkan GPU device-lost crash on AMD graphics cards when moving the camera with ray-traced global illumination enabled (#3715, #3713).

## v0.49.0

### Multiplayer

- Added server economy systems: NPC shopping, market cleanup, property upkeep, town recovery, boss regear and a PvP zone banner.
- Reworked the Market tab into a compact item browser with sortable orders, unit-weighted average prices, collapsed categories and Houses.
- Shops can now restock daily while players are inside. Wiped boss home squads rebuild in loaded towns once due.
- Fixed choppy voice chat by relaying frames as they arrive with an adaptive playback buffer. Hide mute icons on own characters and when muted.
- Faithful chat is now smaller and resizable, and both UIs have a chat collapse toggle.
- Folded the Meitou UI Clan tab into the Faction right-pane sub-tabs.
- Abandoned multiplayer ruins and discarded gear clear automatically. Outpost markers are decluttered and property filters by clan activity.
- Multiplayer campfires expire after 24 real hours (with a panel countdown); camp beds and untouched construction plans expire after 48 real hours.
- Players can offer to pick up prisoners from unlocked cages. Stealth visibility now applies to faction, inspection and seat updates.
- Fixed remaining host/seat-0 coupling for build levels, discovery, announcement cuts and floater tints.

### Dedicated servers

- Added configurable infrastructure maintenance (including NPC turret repair, defaulting to 48 game hours) and zone-local nest relocation on respawn.
- Hardened servers against malformed join keys, repeated clan restarts and background spawn failures.
- Expanded RCON with character rename/age/looks/appearance, clan and coalition management, allowlist, givefaction, recoverowner, announced stop countdown and `unstuck --release`.
- Improved the admin dashboard with faster live stat refreshes, real loop work, cadence thresholds, background NPC modes and chat channel filters.

### Gameplay and building

- Added an Outposts filter toggle to the world map in both UIs.
- Added toggleable white town limit walls in build mode and when hovering the town panel.
- Furniture build gizmos now keep surface-relative height until moved vertically, stay relative to the surface underneath and no longer flicker on hover delete.
- Picking up goods already marked stolen no longer grants repeat Thievery XP.
- Feature requests from the in-game feedback dialog now post to GitHub issues.

### Graphics and performance

- Added AMD FSR 4 frame generation with FSR 3 fallback and bundled FidelityFX providers (#3704).
- Major travel performance improvements: amortized town spawning, pre-warmed travel pipelines, paced grass/foliage and much lower allocation and GC pause rates.
- Optimized ray-traced sun shadows and radiance cache updates for lower per-frame cost.
- Furnace smoke now stays upright across wind pushes (#3159).

### Code mods

- Widened `IPoseModifier` with `AdjustPose` (`PosedSkeleton` `Turn`, `Move`, `LeanAtLeast`), character-aware `NeedsRepose` and richer context (#3697).
- Added `WithheldResidents` to withhold and release individual town residents without killing or despawning them (#3701).
- Added `IStockFillFilter` to inspect and modify vendor and home stock fills before placement (#3701).

## v0.48.0

### Multiplayer

- Servers can let players create persistent channels and opt out of Global. Unopened tabs flash on new messages (#3543, #3192).
- Voice mutes persist across sessions. An icon above a muted player identifies them in the world (#3361, #3296).
- Servers can offer extra starting towns with `spawnTowns`. Both character editors list the choices alphabetically.
- All faction members can trade. Only owners and leaders can sell or give away property.
- Joining a shared faction focuses the camera on a squad of your own characters (#3456).
- Clicking a faction member you cannot control inspects them. Dismissal explains permanent removal and how to leave the faction (#3478, #3655).
- Two players can no longer pay for the same recruit. Captured NPCs become eligible for bounties again once awake and free (#3654).
- Fixed group speed for large servers, queued moves and mixed speeds, and overlapping squad control checkboxes (#3415, #3599).
- Pausing no longer casts an unwanted speed vote. Apply map pins while paused and see stat, tooltip and machine changes immediately (#3476, #3523).
- Wildlife replenishes independently around distant players. Raid notices check the targeted players (#3503, #3519).
- Bodies stay on their floor and respond to clicks where you see them (#3604, #3657).
- Offline prisoners return to their cages after restarts and go free if the cage is dismantled (#3501, #3645).
- Slow connections get the full join window. Disconnecting after joining from Steam or the launcher returns you to the title screen (#3534).
- Favorites stay first in every server browser sort order. Removed the separate in-game pin.
- Hover over the admin badge in chat for an explanation. Only hosts can attach multiplayer saves to feedback (#3446).

### Dedicated servers

- Reduced network traffic and limited building updates to the five-by-five zone area around the camera and areas around remote squads.
- Reduced stalls when loading towns and wilderness, placing or dismantling buildings, finding paths and using /unstuck.
- Busy servers spend less time updating squads, machines, power grids and player panels. Fixed 2x speed dropping toward 1x.
- Fixed missed player updates when several clans viewed outposts or inspected buildings and shops at once (#3441).
- The dashboard now has tabs, color-coded animated chat, clearer tick charts, slowshift and effective game speed.
- Admin and operator logins share failed password counts. Repeated attempts stay tracked even under heavy load.
- F10 and RCON can recruit NPCs without recruitment dialogue.

### Shops and property

- Manage owned and rented properties in the new Plot Management tab in Overview (#3178).
- Choose whether townsfolk can shop at your counter and set separate prices by item quality (#3590, #3573).
- Trade directly from storage, benches and mines, and place purchases straight into them (#3601).
- Shop counters use normal interaction range and stay open for repeat purchases while their offers remain unchanged (#3374, #3660).
- Shoppers approach and face the counter on its floor. Shops reopen each morning even if their squad loaded first (#3659, #3653).
- Bars retain rental rooms when patrons respawn. Hungry residents find food in machines as well as storage (#3447).

### Gameplay and controls

- Bind Camera Orbit and Command to the right mouse button together (#3211).
- The Meitou outpost bar shows upcoming events and countdowns. Rival squad leaders have an amber hover outline (#3209, #2944).
- Alt no longer reveals burrowed skimmers. Use the head slot button to toggle hair visibility (#3317, #3169).
- Change race and sex in the cheat editor. Give Item keeps your search after Enter (#3034, #3010).
- Pinning an inventory keeps trades and loot windows open. Pins sync again after faction and world changes (#3426).
- Dropping items over characters puts them on the ground. Drop onto a squad portrait to hand them over (#3637).
- Loot reach follows ground distance, with shorter reach for theft. Right-click transfers tell you when there is no room (#3626).
- Packless animals no longer take goods from machines. Their inventory shows any goods already stuck there (#3633).
- Fixed conversations failing to open after the speaker requested them and stale character editor scenes after switching worlds (#3518, #3381, #3551, #3562).
- Long text boxes follow the cursor and scroll to the last line. Clipped shadows no longer cover letters (#3483).
- Fixed misleading athletics and stealth bonuses on prosthetic arms (#3490).
- Interrupted saves and obsolete terrain caches no longer linger on disk. Saves can load NPC squads with missing templates (#3640).

### Combat and healing

- Combat experience more closely matches Kenshi for crowded fights, dodges, blunt weapons and very high or low skill differences.
- Fighters approach from the original attack range, accelerate during footwork and retain their attack slot after losing initiative (#3406).
- Fixed circling and defensive attack timing, young animals stopping short and blocks ending before impact (#3629, #3638).
- Setting attackers per target to one overrides mods correctly. The slider shows the active limit (#3418).
- Attack All ends when the last reachable enemy falls. Stray bolts no longer assign an attacker to the victim (#3552).
- Carried enemies stop fighting and attackers stop chasing carriers to hit conscious passengers (#3588, #3529).
- Failed pickups explain why and keep the order queued. Squads stop repeatedly putting down and picking up a fallen leader (#3632, #3605).
- Medics stop walking patients for treatment. Turning off Heal Carried works even with Heal Neutrals on (#3646).
- Wounds no longer catch up all at once on waking or loading. Repair beds show occupants and match Kenshi's healing limits and final treatment (#3413, #3517).

### Towns, travel and justice

- Fast runners follow long routes without doubling back at corners. Fixed walkers repeatedly turning at doorways (#3663).
- Fixed paths beside stairs, across zone boundaries and around rocks blocking automated mining at Stack (#3514, #3437, #3525).
- Patrol members left unconscious regroup after waking. Independent squads drop old player orders (#3652).
- Travellers remember arrival times across unloads. Traders avoid hostile and bandit towns. Stranded caravans and smugglers head to safety (#3450, #3583).
- Mercenaries return all the way home. Faction squads share the cooldown after a town assault (#3553, #3577).
- Crop eaters raid farms according to faction relations. Nest furniture and loot move onto dry ground (#3395, #3510).
- Unoccupied ruins no longer restock on every visit. Homes, unique items and boss chests refill from the correct template (#3486, #3449).
- Town residents determine whether a house is ruined. Town generators, batteries and consumers join the local grid (#3432).
- Town laws, dialogue, assaults and bounty checks follow the character's current town and legal authority. Soldiers enforce the law at home (#3636).
- Actions in camps and outposts affect relations. Fatal wounds count against the attacker even when the victim dies later (#3615, #3528).
- Jail releases put players outside locked buildings. Escape works from your own faction's cages and poles (#3477, #3631).
- Dismantling a pole, cage or bed frees its occupant. Conscious slaves and pets resume their orders when put down (#3631, #3417).
- Shackled escapees can be recaptured. Captives whose master disappears lose slave status (#3576, #3535).
- Slavers store stolen gear, including weapons stripped from captives (#3578).
- Cannibals recognize full poles and take corpses to their nest's cooking pits (#3489).

### Building and level editor

- Buildings with snap sockets join at their edges in build mode, including tilted and stacked pieces (#3691).
- Placement is faster in large bases. Outpost exits prefer the most recently built gate (#3575, #3641).
- Town buildings retain turret, light and interaction points. Fixed missing stair flights and gaps in ruined floors at zone edges (#3380, #3524, #3634).
- Place towns, edit terrain features and fog, and save changes into any active mod.
- Edit interiors and items in the Layout and Items tools. Fix stuff repairs furniture and mounts, and Reset Population follows Kenshi's rules.
- Navmesh Tools can rebuild sectors, edit roads and foliage and paint overlays.

### Graphics and sound

- Faithful and Meitou now have separate graphics presets. Added Potato, revised Low and mapped existing Low settings to Potato (#3522).
- Improved ray tracing and reduced frame spikes on RADV. Nearby campfires share lighting work (#3635, #3382).
- Fixed missing buildings and textures on integrated graphics and buildings fading back in as the camera approaches under memory pressure (#3261, #3555).
- Inventory icons stay visible while textures load and release unused textures when video memory runs low (#3532, #3582).
- Hair fits under headgear as characters appear. Fixed grey lamp reflections on dark hair and missing hair after costume changes (#3624).
- Feet stay planted during upper-body movements. Seated characters stay on chairs and thrones over uneven ground (#3671, #3511).
- Crossbow users react to hits while stumbling. Sleep animations use their intended speed. Natural armour no longer appears as clothing (#3509, #3504, #3613).
- Simple terrain blends similar layers smoothly. Fixed light leaks through terrain and indoor shadows from hidden rocks (#3538, #3484, #3643).
- Blood stays visible at small decal ranges. The Faithful map draws roads faster (#3507, #3462).
- The ray-traced character lighting switch appears with either ambient occlusion mode.
- Christmas lights follow roof contours, including towers and recesses. Fixed gaps in the tree star and overlapping outfit windows (#3608, #3630).
- Fixed muffled headphone audio. Mining respects Machine Volume (#3513, #3398, #3263).
- Town machinery moves and makes noise only when worked, and ruins stay quiet (#3495).
- Incoming trades play a chime. Restored missing offer, invitation and tutorial sounds.
- The Metal debug menu now includes Tools and Overlays (#3473).

### Language and launcher

- Added Ukrainian for the game, dialogue, names and launcher, including gender-specific dialogue substitutions (#3520).
- The launcher separates Faithful and Meitou presets, with searchable settings, performance indicators, pinned tabs and smoother scrolling.
- Organize mods by category, check conflicts and copy mod information. Improved dragging and compacted the toolbar.
- The launcher can read mod lists from newer server builds (#3627).

### Modding

- Dedicated servers can run server-only plugins without client installs. Added character spawn hooks (#3138).
- Hide or reveal named body regions through armour, appearance extras and live mod overrides (#3563).
- Dodge modifiers affect combat. Camera modifiers work without a GPU. Container items no longer count as worn gear.
- Fixed hidden Command Dock buttons, combined name tag overrides and Escape handling in custom map modes.
- Read-only text boxes retain colors and scroll to the last line (#3650).
- KenshiLua widgets use screen-relative placement, keep their rows and release them on removal. World-to-screen projection respects camera roll.
- KenshiLua amputation applies blood loss, drops the limb and knocks the character down while leaving prosthetics alone.
- Faulty goal hooks and code mods during Lua startup no longer bring down the game. Logs identify failing HUD mods and task overrides (#3603).
- The title scene tolerates renamed Greenlanders. Missing body texture diagnostics identify the race and mods that changed it (#3539, #3589).

## v0.47.1

### Christmas

- A one-time banner lets you enable snow and overcast skies, keep your current settings or disable all Christmas effects.
- Rooftop Christmas lights are visible from nearly 2.5 times as far away.
- Each character's Christmas outfit choices now persist across saves and multiplayer reconnects.
- Fixed sleigh riders sometimes appearing to run instead of sitting down.
- The sleigh now looks ahead and climbs faster to clear hills at high speeds.

### Multiplayer

- Fixed a skipped multiplayer update when one player inspected a rock while another viewed an outpost.

## v0.47.0

### Christmas

- From December 23 through 31, visit the tree at The Hub, meet the snowmen and drop items to wrap them as presents.
- The Christmas menu pits 20 Santa-clad Tech Hunters against 100 Thralls in the Ashlands.
- Extras lets you toggle the Christmas menu, festive lights, decorations, snow and overcast skies.
- Open Christmas next to the inventory pin to mix and match Kenshmas outfits, hats, a white beard and a Santa belly without changing gear.
- Admins can fly a two-seat sleigh pulled by six Garru at up to 500 km/h, queue stops, hover and land on slopes. Listen for bells and Santa calls.
- Admins can park or hand over the sleigh, or load a carried passenger, including an unconscious NPC or another player.

### Multiplayer and dedicated servers

- Clients and servers must both update for multiplayer protocol 102.
- Reduced server work in crowded towns and worlds with many bases. Servers can catch up after a long tick (#3499).
- Smoothed NPC movement, first steps and teleports, and restored full-speed ragdolls on busy servers (#3499).
- Offline characters unload on server startup and disconnect. A warning tells you when characters must stay in the world, including during combat.
- Fixed lost characters and empty squad buildup when players join, split or leave factions (#3455, #3557).
- Fixed saved carry links for returning players and stopped two players from claiming the same loose item (#3499).
- Joining on a translated install now finds The Hub when a fallback spawn is needed.
- Hibernating machines stay paused even with offline protection off.
- Bought and rebuilt town houses stand immediately after loading for every player faction (#3409, #3411).
- Player shop counters keep prices, buy orders and the Trade switch across saves (#3459).
- Empty shops survive saves and can respawn vendors.
- Boss respawn now covers prolonged unconsciousness and returns captives to loaded hometowns.

### Gameplay and controls

- Grid Snap in the Meitou HUD can align to the building underneath the object you're placing (#3497).
- Haulers stop putting back supplies they just fetched for a lower-priority machine job (#3428).
- Characters asleep when a save loads can get up for work, and hungry residents beyond the outpost radius can find food stores (#3438, #3468).
- Right-clicking another faction's open cage now puts the animal you're carrying inside (#3408, #3465, #3466, #3467).
- Guards stop repeatedly lifting stranded bodies and avoid starting an eviction when every gate is shut (#3443, #3457).
- Slaves stay with their masters across squad unloading, including chains of ownership and squads with multiple masters.
- Retained wild squads keep their dead and count toward item totals and vendor cleanup.
- Fixed the camera jump at the start of a middle-mouse turn (#3463).

### Interface and graphics

- Item comparisons skip worn gear and armour without a matching slot, and use the precision shown in the tooltip (#3544).
- Meitou buttons keep their background with mods that repaint Kenshi_UI.png (#3470).
- The launcher previews preset values. Quality tiers now start just above Low, and Medium disables ground parallax (#3491, #3492).
- Hardware detection picks presets by Radeon model and enables DLSS frame generation by default on RTX 40 series and newer cards on Windows.
- Fixed FSR noise on Radeon APUs and added an FSR 4 model selector that also works on Linux (#3436).
- The Steam overlay now works on Linux when starting the game from the launcher (#3542).
- Reduced stutters from terrain shadows, portraits, character rendering, texture streaming and town loading (#3318).
- Reduced CPU and GPU load in crowds and large battles, including blood pools, wall splashes and footprints.
- Sped up ambient occlusion and reduced Ultra's indirect lighting cost at lower frame rates.

### Modding

- Code mod API 10 adds self-sizing, frameless Meitou HUD docks with image support and fixes mod panel layout (#3421).
- Added hooks for virtual zone origins, cleared zones, building hibernation and world shifts (#3475).
- Mods can prevent wild squad removal and find characters in saved platoons (#3506).
- UI mods can choose whose presence reveals a building's interior with `AddInteriorOpenerFilter` (#3505).
- Lua mods now share one `_G` and start in load order, matching KenshiLua (#3394).

## v0.46.2

### Multiplayer and dedicated servers

- Fixed a server freeze for all players caused by concurrent corruption of the map pin cache during parallel seat capture (#3472).
- Made the shown-machine view cache thread-safe during parallel seat capture.
- Promoted clan leaders can now run their faction's shop counters (#3405).
- Clan-owned town houses keep their town across saves (#3425).

### Gameplay and controls

- Hungry characters with full inventories can now eat directly from a food store (Fixes setting, on by default) (#3375).
- Characters indoors now draw their hip weapon when it fits the space better (#3393).

### Interface and graphics

- Kept the inventory window within screen bounds (#3376).
- Fixed cursor movement onto a trailing space at the end of a line in edit boxes (#3427).
- The main menu now shows the last played region behind the title in every language (#3424).
- Improved object and rock ground blending, lit distant rock undersides, shaded far grass, steadied lamp and leaf shadows, and fixed animal knee snapping on slopes (#3458).

### Modding

- `IShelterSource` is now queried only where shelter is used and preserves corpse flies under shelter (#3464).

## v0.46.1

### Multiplayer and dedicated servers

- Joining players with unaccepted server rules keep their characters held out of the world and frozen until they accept, with a notice shown to returning players.
- A faction's last player leaving no longer orders its independent squads to rest (#3454).

### Modding

- Added the `IShelterSource` mod hook so code mods can provide roofed or enclosed shelter for weather, combat, machines and lights (#3448).

## v0.46.0

### Multiplayer and dedicated servers

- Clients and servers must both update for multiplayer protocol 94.
- Added a per-outpost Ally building setting (Off, Ally, or Coalition) to control allied building in multiplayer outposts.
- Added a server join rules prompt read from `multiplayer/rules.txt` with per-player acceptance tracking.
- Added RCON `buildings` and `dismantle` commands for server administrators.
- Bans now block both player identity and IP address by default, with `--no-ip` and `--ip` options.
- Reduced `--no-road-building` (`noRoadBuilding`) exterior building clearance from 50 m to 25 m (#3400, #3414).
- Picking up downed neutral clan members now requires a pick-up offer, AI rescue skips other clans, and Get dropped moved to stacked HUD banners.
- Multiplayer weather now stays in step with the server across small clock corrections (#3423).
- Downed bodies on dedicated servers fall to interior building floors instead of stopping on sunken terrain above them (#3228).
- Normalized mod and install paths in multiplayer data fingerprints to avoid spurious mismatches and relaunch loops.
- Fixed a race in parallel faction view capture when warming owned-property caches.
- Fixed level building lookups on multiplayer clients joined from the title screen.

### Gameplay and controls

- Right-clicking player shop counters now shows the talk pointer and opens the trade menu.
- Attackers now keep their swing heading and target list once tracking ends so swings follow the intended direction (#3322).
- Combatants now use vanilla timing for blocks and dodges, and the late defence setting was removed.
- Clamped combat attack slots to 1..5.
- Fighters can now strike sleeping targets across the navmesh hole cut by their bed (#3354).
- Right-clicking machines inside town houses now offers Use and Loot, and changes left inside them survive saving and loading (#3289).
- Characters can now operate machines that produce no output, such as modded sitting fires and benches (#3337).
- Traders whose dialogue has no passing Trade line no longer open a shop on right-click (#3277).
- Hired squads now clear short-term grudges against their employer's side while still ending contracts on deliberate crimes (#3293).
- Workers refused by a full machine now replan to another workplace instead of looping at the full slot (#3295).
- Nearby squad members now stay together on ground moves by sharing turns and pacing faster runners.
- Long navmesh routes now end where walkers can continue instead of running into dead ends and turning back.
- Carried bodies stay in the world when their original squad or town unloads (#3271).
- Unloaded sectors with Wild squads stay enabled now cap retained homeless squads per biome and preserve their town stay timer (#3324).
- Characters inside sunken houses now stand and lie on the building floor rather than lifting toward clipped terrain (#3329, #3333).
- Building collision rays now ignore back faces so ceilings and foundation undersides no longer block selection or placement (#3328).
- Researchable town buildings disabled Saloon and Hive Commune Hut while keeping retired copies intact in existing saves.

### Interface and graphics

- Added live cross-category search to the Meitou UI tech tree.
- Added a Roads toggle button beside Filters on the Meitou map and kept the build menu Roads toggle scoped to build mode.
- The building selection panel now updates level building owners live when ownership changes.
- Fixed locked settings sliders still responding to quick-switch clicks.
- Feature requests from the in-game feedback dialog now post to Discord `#suggestions` instead of opening GitHub issues.
- Fixed black patches on nearby smoothed rocks and extended GI world-space occlusion to 1.4 km (#3423).
- Indoor characters keep the game's ambient light instead of turning black while Indoor GI is off (#3344).
- Fog volumes now extend past the water plane as in the original game (#3253).
- Studio portraits and the character editor stage now draw characters upright regardless of live body lean (#3300).
- Sped up large crowds and battles across simulation, character posing (SIMD bone blending), blood trails, and render submission.

### Modding

- KenshiLua mods now run in `mods.cfg` load order (#3311).
- KenshiLua `onPlayerSerialise` data is now saved and loaded with saves using KenshiLua's typed `GameData` maps (#3312).

## v0.45.0

### Multiplayer and dedicated servers

- Clients and servers must both update for multiplayer protocol 91.
- Reduced `--no-road-building` (`noRoadBuilding`) exterior building clearance from 250 m to 50 m.
- Multiplayer clients now hear combat block sounds and see parry sparks from the server (#3360).
- Multiplayer hosts and admins can now use the quicksave key binding and see the server's save result (#3342).
- Clan barter withdraws both offers before delivery and rolls back cleanly if an item transfer fails (#3321).
- Cleared stale multiplayer ragdoll poses after characters are healed or put down (#3358, #3363).
- Faction owners see how many offline members are on a squad's control list, and can clear them with one tick.
- A squad whose control list names only former members no longer counts as unattended while the faction's owner is connected.
- Changing a squad's control list, owner or membership brings its departed characters back at once when someone can control them again.
- Linux servers on CPUs with P-cores and E-cores send updates more evenly: they are now built on the P-cores.
- Servers create far less memory garbage with many players near NPCs.

### Gameplay and controls

- Hauling-to jobs now top up partially full machine inputs instead of waiting until an input runs empty (#3270).
- Operating orders stop at full machines or empty queues, and bench workers carry unstored finished items until full (#3292).
- Machine operators haul away only what their machine produces rather than unrelated carried items like repair kits (#3291).
- Upgrading a farm preserves its remaining ripe harvest (#3367).
- Player characters again consider fetching food from storage when hungry (#3345, #3355).
- Animals skip food that cannot fit in their inventory so dogs can still pick up severed limbs (#3074).
- Characters release unreachable home beds instead of looping on failed walks, and squadmates reserve fallback beds they walk to (#3357).
- Fogmen treat their nest as their town so they put captives on prisoner poles instead of wandering with them (#3349).
- Homeless squads keep their retreat town for the whole walk so bandits stop turning back and forth on the spot (#3231, #3279).
- Walkers step up to wall-end corners before turning so they no longer get stuck against walls.
- Characters respect door-opening task eligibility when approaching closed doors (#3372).
- Travelling squads that reappear inside cliffs or terrain snap to nearby walkable ground (#3064).
- Fixed navmesh border pruning and skipped broken NaN map features so rooftops and zones like the Crags build clean navmeshes (#3236, #3279).
- Combatants contest initiative again right after a block ends (#2951).
- Characters stay wanted by a faction after their bounty is paid out, and hostile diplomats can be turned in even without a bounty.
- Deleting a purchased house in the level editor clears its placements and interior effects (#3071).
- Enabled screen-edge camera scrolling on Linux (#3223).

### Interface and graphics

- Added an optional item comparison tooltip (off by default) with a Comparison deltas sub-option for hovering unequipped gear (#2828).
- Wind generator Power Output tooltips now name light wind separately from damage instead of blaming damage at full condition (#3340).
- Character editor prefetch now loads only the selected draft and spreads picker work across frames to reduce stutter (#3353).
- The character editor's Face row stays visible and greyed out when a race has only one playable head (#3006).
- Body parts stunned past their maximum fill the full Meitou medical bar instead of drawing an empty track (#3273).
- Clipped bleeding arrows inside Meitou medical bars so heavy bleed indicators no longer spill past the bar (#3283).
- Characters under open warehouse canopies remain visible and selectable (#3174).
- Missing-character debug markers now appear only when debug boxes are enabled (#3095).
- Translated previously untranslated UI prompts, warnings, key bindings and the faction dye button (#3379, #3387).
- Fixed a startup crash on keyboard layouts without a World1 scancode (#3250) and decoded non-ASCII Windows key names as UTF-8.
- Fixed Vulkan ray-traced GI acceleration structure buffer sizing across driver build flag combinations (#3282).

### Modding

- Multiple code mods can now show status values and tooltips side by side on the character panel, moving overflow values into the tooltip.
- Expanded KenshiLua bindings with live character and furniture spawn handles, squad sizes and MyGUI coordinate tables (#3314).

## v0.44.1

### Multiplayer and dedicated servers

- Fixed a crash that could repeatedly restart a server after loading a save when a character disappeared during ragdoll setup.
- Permanent allies and coalition members can repair each other's buildings, doors and gates (#3268).
- Linux servers keep trying to use huge pages when the kernel rejects an individual memory region.

### Gameplay

- Hired mercenaries guarding an outpost look for beds nearby instead of walking back to their hiring town (#3251).
- Taking loose items from shelves in unoccupied buildings no longer counts as theft (#3272).

### Interface

- The in-game WIKI button now opens https://kenshiwiki.com.
- Restored missing characters in translated settings for the main menu scene and map pins (#3238).

## v0.44.0

### Multiplayer

- Clients and servers must both update for multiplayer protocol 89.
- Added `--no-road-building` (`noRoadBuilding`) to block placing or moving exterior buildings within 250 m of roads.
- Added `--npc-redress` (`npcRedress`, default 24 game hours) so NPCs stripped by players regain clothes, armour and weapons.
- Expanded client-side prediction to inventory swaps, auto-equip, trading, research, crafting, jobs and squad changes.
- Multiplayer UI state, unit details and nearby talkable NPCs update faster on clients, even during slow server ticks.
- Coalition chat is hidden when you are not in a coalition, and Faction chat is hidden when you are alone.
- Freed vendors and bosses that the server already replaced are removed instead of standing idle.
- Bar recruit respawn refills hired-out squads with new recruits instead of counting leftover patrons as full.
- Busy servers cut tick memory traffic and parallelize AI passes, player view capture and autosaves.
- Added `--sim-threads`, `--pin-cores` and `--huge-pages` (`simThreads`, `pinCores`, `hugePages`) for Linux dedicated servers.

### Gameplay and controls

- Player-built houses, walls, gates and furniture can now be moved in the level editor's transform window.
- Pressing Shift+F12 in play shows a one-time hint pointing to F10 Tools for the level editor.
- Talkable NPC indicators stay steady instead of flickering between dialogue rolls.
- Researchable town buildings hide deprecated old buildings while keeping retired copies intact in existing saves.

### Interface and graphics

- Added a Roads toggle on the world map, Shift+F11 road overlays, a Meitou build menu Roads toggle and a normal-view world roads option.
- Added a Two-row portraits option on the Meitou squad dock (on by default) to keep full-size portraits in larger squads.
- Incompatible limb slots dim dark red in the Meitou UI while dragging a prosthetic limb.
- The Meitou inspector speed readout now reflects the active Walk or Jog speed cap for player and selected characters.
- Broken doors in the Meitou building inspector no longer show raw colour tags in their condition text.
- Hybrid tone mapping is the default tone map operator again.

## v0.43.3

### Multiplayer

- Below 15 ticks per second, dedicated servers send two updates every three ticks by default. Set `adaptiveSendRate` to false to opt out.
- Busy servers allocate less memory when preparing player updates, inventory views and character stats.
- Dedicated servers record anonymous player positions with real and in-game time every five seconds in `positions.sqlite3`.

### Simulation and loading

- Pathfinding, squad movement, NPC hearing and loading vegetation use less temporary memory.

## v0.43.2

### Multiplayer

- Hosts can adjust world difficulty before starting a new game in either interface. Existing saves keep their settings (#3276).
- Set server difficulty with `--world-setting` or `worldSetting` in `meitou.server.json`. New clans inherit the bandit looting setting (#3276).
- Busy servers spend less time on NPC updates, visibility checks and preparing updates for players (#3286).
- Clients and servers must both update for multiplayer protocol 88, which carries modded body shapes into the editor (#3188).

### Gameplay and controls

- Corpse Disposal workers can empty their faction's cages and peelers. A body inside no longer blocks cleanup elsewhere (#3262).

### Graphics and modding

- Modded body shapes update as you move sliders in character creation and at plastic surgeons. The GPU now handles the deformation (#3188).
- Mods can use `LookExtras.Bulges` for editor shapes that combine with simulation effects instead of replacing them (#3188).
- The Shapes toggle hides effects marked `HideableInEditor` in the preview without changing your character or save (#3188).

## v0.43.1

### Multiplayer

- Dedicated servers use less memory and do less work per tick when updating players and preparing autosaves (#3259).
- You can build inside your own outpost when a nearby player's outpost overlaps it and yours is closer (#3234, #3245).
- Wilderness camps and other clans' buildings no longer expand your outpost boundaries. Loading a clan save corrects inflated radii (#3234, #3256).
- Characters no longer appear to walk while still getting up on the server (#3247).

### Combat and recovery

- Checking when a character will wake up no longer puts them into a coma after loading a save (#3246).
- Getting up after crawling plays correctly. A second knockout while standing up no longer leaves characters ignoring orders (#3247).
- Characters staying low stand up under an immediate melee threat. Attackers no longer repeat the same melee alert every tick (#3247).
- Roaming squads follow an acting leader when their leader goes down, keeping patrols moving (#3247).
- Animals stay in bed even when danger interrupts their rest. You can pick up conscious NPCs in beds (#3233, #3243).

### Interface and graphics

- New and reset configurations now apply the High graphics preset correctly (#3248, #3260).
- The Meitou warning window catches clicks and scrolling before they reach the screen behind it (#3226, #3240).
- Market listings show weapon models and item grades, with separate counts for each quality at the same price (#3230, #3241).
- Animal inventory windows expand to fit large grids (#3232, #3242).
- Regional title scenes show local fog. Arach and the Ashlands use noon lighting, with new views of Shark, the Ashlands and the Bonefields.

## v0.43.0

### Multiplayer

- Protocol 87 requires players and servers to update together.
- Leaving a clan selects the characters you brought in, even across squads. Only you can take, trade or dismiss them (#3193).
- Carried NPCs stay with you while offline and on return. Carry links survive clan saves and reloads (#3166).
- Returning characters pause for up to two minutes while you load, unless already in combat or otherwise ineligible (#3167).
- Join errors now identify mismatched ground repair menu settings (#3213).
- Servers using `--daily-restock` now refill NPC shops at midnight each game day.
- Reduced server pauses during autosaves and improved performance in busy worlds (#3214).
- Dedicated and menu-hosted servers enable dynamic PGO by default. Hosts can override it with .NET runtime settings.

### Gameplay and controls

- Controls opens on an interactive keyboard and mouse overview of game and mod bindings. Key bindings remains the second tab (#3177).
- Edit a binding or assign a key directly from Overview, preserving an action's other bindings.
- Auto, ANSI, ISO and JIS keyboard previews use active layout labels and show unsupported keys disabled.
- Search the overview by action, key or mod, and filter game controls, mod controls or conflicts.
- Long settings drop-downs have draggable scrollbars matching the settings list.
- Choose from five colours when creating or editing map pins in the Faithful interface.
- Idle portraits now show their highlight in the frameless Meitou interface (#3176).
- Selecting a squadmate already shown in a trade window no longer opens a duplicate inventory (#3184).
- Reopening a shop or fence refills item charges and clears stolen marks on displayed goods (#3162).
- Shop counters explain when only the faction owner can manage stock (#3201).
- Fixed characters getting stuck on Attack after defending themselves (#3181).
- Temporary enemies now count as hostile when choosing the mouse action (#3198).
- Stealth experience now accounts for nearby observers and whether the character is moving (#3165).
- Wandering NPCs and patrols retry blocked routes instead of standing still indefinitely (#3214).
- Animals no longer lose limbs from being eaten, stretched on a rack or suffering worsening injuries (#3202).
- Indoor power checks now use the correct town (#3207).
- With the lockpick label fix enabled, the pointer and menu show 0% at or below the minimum chance (#3208).
- Engineering Research and similar items now appear under Items in the debug catalogue (#3191).

### Graphics and audio

- Fixed a shader crash when using lighting hooks with `--low-end` (#3204).
- Distant rocks and cliffs no longer glow too brightly at dusk and night (#3203).
- Fixed red patches in lamp shadows on metallic characters (#3227).
- Furniture and loose items on uncovered rooftops now receive outdoor lighting (#3210).
- Mounted turrets hide with their building floor, including mounts beyond the walls (#3164).
- Corrected the starting angle and spin speed of flying debris (#3161).
- The Machine volume slider now controls ovens and other machines whose sound changes with efficiency (#3173).
- Leftover temporary graphics pipeline cache files are cleaned up on startup and after failed saves (#3206).

## v0.42.0

### Multiplayer

- Protocol 85 compresses world updates with Zstandard. Players and servers must update together.
- Choose a multiplayer name before joining. The game no longer uses your system username. Headless clients can supply `--player-id`.
- Movement stays smoother at low frame or server send rates, and repeated move orders no longer pull characters back (#3194).
- Knockout timers keep counting down for characters whose players have left, even when offline characters are frozen.
- Captive NPCs keep their town squad membership across unloads, saves and reconnects.
- NPCs stay active at 15 TPS. Busy servers spend less time on world updates, town duties, ownership checks and sending updates (#3194).
- Dedicated servers disable the admin pause key by default. Use the HUD or re-enable the key with `--admin-pause-key on` or `"adminPauseKey": true`.
- Find NPCs by partial name with `npcs <name>` in RCON or the web console, including dormant NPCs, prisoners and bodies.

### Controls and interface

- On the Faithful map, Shift-click to place a private pin or click a pin to edit it. Enable Map pins in settings for singleplayer.
- The tactical ping wheel now appears only in multiplayer.
- F10 → Relations gets a draggable Meitou window with instant search and smoother scrolling through long faction lists.

### Trading and animation

- Hover over goods to see contraband warnings. Traders now react correctly when refusing illegal or stolen goods.
- Feet tilt to match slopes only when planted, and three-segment legs no longer snap at the knee (#3196).

### Main menu and graphics

- The Meitou title screen now defaults to Where you left off, remembering your last region in singleplayer and multiplayer.
- All 69 base-game regions have title scenes with local weather. Only Okran's Pride uses the warm lighting and sun shafts.
- Title characters and props sit on the visible ground, including the wanderer inside the Deadlands bar.
- Volumetric haze is optional under Haze expander and defaults to off, including for existing settings.
- Reduced shader cost, corrected terrain shadows in reflections and fixed excessive glints at night (#3189).
- Vulkan now checks buffer and image access bounds to help prevent GPU memory faults.

## v0.41.0

### Multiplayer

- Protocol 84 requires servers and players to update together.
- Dedicated servers enable Slowshift by default, stepping between 30 and 15 TPS under load while allowing 2x votes (`--slowshift off` or `"slowshift": false`).
- Servers with `--player-quicksaves` (`playerQuicksaves`) let players (admins only in Clans) use `/quicksave` and `/quickload` in chat, once per minute (#3116).
- Faction membership now carries over across Steam host transfers.
- In Esc → Players, hosts can assign waiting guests to vacant clans before creation and use Make owner to recover faction ownership.
- Admins can force any weather or return to the region schedule from F10 → World / Spawn → Weather, synced to all connected players.
- Busy servers handle NPC replans and captive searches more promptly and spend less time on benches, town duties, loose items, camp counts, replication and navigation.
- Transferring or selling a town house now reliably transfers its interior furniture.

### Gameplay and controls

- Improved long-distance pathfinding and repathing to prevent stalled far routes, off-mesh retry loops and sudden U-turns (#3142, #3153).
- Parallelized group movement floor searches and streamlined construction builder assignment.
- Ditch Items now deposits resources into nearby machines with input room, such as campfires (#3160).
- Building worker slots are now shared and enforced across both player and NPC workers (#3154).
- Caravan traders now keep their stock in their members' worn backpacks, matching the original game (#3150).
- Visiting caravans now patrol player outposts and nests instead of standing idle (#3156).
- Destroyed player walls now stay broken and attackers only smash valid wall targets (#3149).
- Nests and camps now report as wiped out when no intact squad remains and no replacement fits.
- Outdoor ragdolls now collide with walkable foliage and lift out of terrain instead of sinking through (#3144).
- Animal characters with weighted FCS race lists now spawn, save and animate using their rolled race (#3141).
- Characters no longer drift from combat steering while dodging (#3139).
- Orbiting the camera now locks the cursor on Windows and pauses hover repicks.

### Interface

- The Player Shops banner can now be dismissed for the current town visit in both Meitou and Faithful UI.
- In Meitou UI, entering Build mode closes open floating windows, windows opened afterward stay on top, and closing the map clears its viewport (#3146).
- Fixed scrolling long New Game start descriptions in both Meitou and Faithful UI (#3137).
- Updated "Where you left off" title scenes with custom weather, time, bar interiors and distant leviathans; the watchtower and road fight stay in Okran's Pride.
- Press F10 (Ctrl+F10 on Metal) on the main menu to switch between title scenes live.
- Missing, unreadable or out-of-memory optional UI art now falls back cleanly instead of crashing (#3145).

### Graphics and performance

- Per-channel soft shoulder is now the default tone mapper, keeping midtones faithful while rolling off bright highlights without hard clipping (#3171).
- Volumetric haze now matches flat haze, uses a single toggle under Sky & weather → Haze, and adds Day (0.2) and Night (1.0) strength sliders (#3171).
- GI probe relocation now runs in probe-only GI as well as hybrid GI, fixing dark probe leaks on shaded walls and balconies (#3171).
- Fixed foot placement for Blood Spiders and other multi-legged animals, and aligned crawling characters and partial-limb ragdolls to terrain slopes (#3170).
- Fixed traced grass eviction during patch replacement on Vulkan and Metal.
- Fixed terrain height lookups for picking and ground queries on Metal (#3140).
- Cached frame-generation system cursors and reduced transient allocations in HUD formatting and navigation tile generation.

## v0.40.0

### Multiplayer

- Protocol 82 requires servers and players to update together.
- When you leave a faction or are kicked, your new clan keeps the towns the faction had discovered and explored.
- Several players can talk to the same trader and shop at once. Everyone sees the same stock, and items on another player's cursor are reserved.
- Removed the trader time limit and the `--trader-time-limit`, `--trader-time-seconds` and `--trader-window-seconds` server options.
- Servers can set `adminPassword`, `rconPassword` and `hostToken` in `meitou.server.json`. Non-empty environment variables take precedence.
- Busy servers spend less time updating NPCs and sending world changes, with fewer stalls during construction and town loading.
- NPC movement looks smoother between updates. The server stats panel now groups active characters by how often they update.
- Relations can now show all factions, player factions only or NPC factions only (#2821).
- Prisoners under offline protection keep their cages reserved (#3122).
- Mineable rocks stay visible at other clans' outposts (#3107).
- Crossing zone boundaries now refreshes nest structures and debris (#3129) and clears old furniture from emptied or remodelled homes (#3133).

### Gameplay and controls

- Group speed now carries through combat, pursuit and Attack Move by default. Hosts can turn off Keep group speed in combat in Advanced (#2733).
- Fighters waiting for an attack slot now defend against sweeping blows (#3123).
- Characters now reach cages and feeding poles on the correct floor (#3129).
- Fixed routes through doorways where a wide landing prevented characters from entering or leaving (#3132).
- Shopkeepers no longer interrupt doors that are already opening when they unlock a building (#3113).
- Building effects no longer inflict gas or burn damage on nearby characters (#3119).
- Rooftop farms can now be selected at roof level (#3131).

### Interface

- Map tooltips now show population counts, resident factions and hostile occupiers in both Faithful and Meitou UI.
- The Market's Show button moves the camera to a house and selects it when it's within camera range (#2759).
- Hover over a shortened building title in Meitou UI to see its full name (#2961).
- In Give Item, Tab and Shift+Tab cycle through matching names without changing quantity or quality (#3010).
- Loot into backpack moved from Controls to Advanced, next to Item rotation (#3109).

### Graphics and performance

- Interactive grass bends under nearby characters and animals and springs back as they pass. It's off on Low and in Faithful (#2388).
- Raised gates stay visible as they close, even when the raised gate reaches another floor (#3110).
- Reduced the cost of lighting rooms with lamps (#3114) and prevented character lighting requests from piling up (#3136).
- Improved indirect lighting on moving views and stopped hair from interfering with skin lighting (#3126).
- Reduced flicker from invalid motion data when using temporal upscaling (#3111).
- Fixed crashes during global illumination and ray tracing updates.
- Fixed full-screen startup crashes on Windows Radeon systems and stopped DLSS hooks from loading on unsupported drivers (#3135).
- On macOS, joining a server from the launcher now skips the Metal title screen (#3128).

### Launcher (released separately)

- Copy and paste mod load orders, preview missing mods before applying and undo the last import (#3068).
- Hide disabled mods without losing their place in the load order. Moving enabled mods skips hidden entries (#2984).
- Adjust interface scale from 75% to 150% in Settings. Ctrl+0 resets it to 100% (#3009).
- Fixed a macOS startup conflict between Vulkan loaders (#3106).

## v0.39.1

### Multiplayer

- Protocol 80 requires servers and players to update together.
- Hosts now control Item rotation and faction dye rules (`--dye-all-gear`: `off`, `per-item` default, or `on`), shown as Overridden by host.
- Servers can cap time per player and shop with `--trader-time-limit`, `--trader-time-seconds` (60) and `--trader-window-seconds` (300) (#3075).
- Smoother multiplayer under server load with real-time snapshot pacing and lower background AI, faction and job costs.
- Characters no longer stay stuck lying down when a brief knockout ends between server updates (#3083).
- Prisoner bail dialogue choices now open for the player who started the conversation (#3090).
- Wilderness resource deposits stay usable after the previous miner goes offline (#3053).
- The trade sound now plays only for the trading player and only when a deal succeeds (#3051).
- Multiplayer health bars and tooltips now show translated body part names (#3037).

### Gameplay and controls

- Turning in wanted player captives at bounty desks or rival cages now pays out their bounty, and paying bail clears the booking faction's bounty.
- Rescuers now prefer repair beds for skeletons, controlled by the new default-on "Repair beds for skeletons" Fixes setting (#3060).
- Outpost dialogues such as the Crab Tournament now trigger reliably based on the speaker's outpost town (#3085).
- Building interaction spot previews now show on repaired town houses, multi-floor rooms, wall tops and exterior snaps.
- Buying empty bags places them into an open backpack before using other inventory slots (#3063).
- Right-clicking worn shackles in an inventory now opens the shackle action menu (#3067).
- Shift-clicking Attack All now assigns the Attack Enemies job (#3091).
- Highlight can now be bound to standalone Alt without breaking Alt key combinations (#3080).
- Numpad `/` bindings now take precedence over the squad camera tour (#3098).

### Interface and mods

- Meitou UI floor buttons now follow the active building's floor range (#3121).
- Unreadable Workshop or local mod folders are skipped instead of stopping mod discovery (#3024).

### Graphics and performance

- Reduced GPU cost for water, terrain and sky rendering, including half-precision shader math on Metal (#3112).
- Quality presets now scale water grid size (256 Low/Medium, 512 High, 1024 Ultra) and enable water surface shadows on Ultra (#3112).
- Switching away from the Low quality preset now restores ground parallax and displacement (#3112).

## v0.39.0

### Multiplayer

- Protocol 78 requires servers and players to update together.
- The Multiplayer menu now asks you to choose a username on your first visit.
- Camera movement, water and visual effects stay smooth between server updates (#3073).
- Only the player who ordered prospecting sees the results (#3057, #3069).
- The active contracts list now shows only contracts involving your faction.
- Each clan earns its own Thieves Guild rank. The Meitou Faction tab shows your faction’s membership under Information.
- Both faction screens now list every coalition, its leader and its members. Active wars show who is fighting on each side.
- Right-click an enemy character to offer peace, accept an offer or withdraw yours. Timed offers now show how long you have to respond.
- When war requires mutual consent, Attack Unprovoked proposes war without calling allies. Issue the attack again once war starts.
- Both players see the sparring challenge countdown. Move, Follow and Stop now release sparring partners.
- Press O to search the player list by name or faction in either interface.
- The Clans guide now explains boss fights, pursuit and loot.
- In Clans, merging factions keeps your selection. After switching squads, orders go to the visible squad.
- Server announcements stay on screen for ten seconds in both HUDs.
- Metal clients now skip local saves and new game requests while connected to a server (#3055).

### Server administration and performance

- Moderators can warn players from the Players window, web dashboard or RCON. Players must type “I understand” to dismiss a warning.
- Review warnings and acknowledgements in the Players window, web dashboard or with the RCON `warnings` command.
- Run `respawnvendor --all` in RCON to restore missing vendors across all towns.
- Add `--squads` to `respawnvendor` to restore missing NPC shop squads in one town or across all towns.
- Servers now limit new faction and building names to Latin letters, digits, spaces and punctuation. Use `--allow-non-latin-names` for other scripts.
- New faction names must be unique and at least three characters long, including a letter or digit. Existing names stay unchanged.
- The RCON command `bounties` is now `clear-bounties`. It clears the target’s bounties.
- Server bosses now face one melee attacker at a time by default. Adjust this with `--boss-attack-slots`.
- Bosses and guards stop pursuing enemies beyond 500 metres from home by default. Set `--boss-leash 0` to remove the limit.
- Relations between NPC factions stay fixed on servers by default. Use `--npc-relations-change` to let them change during play.
- Dedicated server logs now keep up to 200 MiB per file. Player logs retain the 10 MiB limit. Set `MEITOU_LOG_CAP_MB` to change either limit.
- Servers lower game speed under sustained load and restore it when performance recovers. Speed votes are preserved (#3076).
- F11 shows server tick time. Shift+F9 shows ping below the frame rate in multiplayer (#3076).
- Reduced server time spent on AI, collision checks, turret targeting, memory cleanup and ragdolls.

### Gameplay and controls

- Advanced settings and server options now allow limits up to 2,048 for faction size, squad size and squad count. Sliders mark the old 256 limit.
- Right-click JOBS to suspend every job, including those that normally stay active with JOBS off (#3059).
- Toggle faction dye on each item with the inventory droplet. Your choice stays with the item and is visible to other players.
- The new “Per item” mode under “Dye all colourable player gear” lets you enable dye on individual pieces that normally hide it.
- Reroll a name in the character editor to pick a different name from the recruit pool (#3081).
- Building previews now use the placement location to choose parts, matching the finished building (#3018).
- Building placement and queued previews hide blocked interaction spots and check for floor support and room clearance indoors.
- Plants no longer poke through floors or block paths on entrance stairs, even in ruins.
- Hold Shift to double free camera speed. The mouse wheel now adjusts speed in larger steps above 1000%, up to 5000%.

### Interface

- Discord Rich Presence now shares solo and multiplayer activity by default. Turn it off under Interface → Discord Rich Presence (#2903).
- Stats & Vitals shows the players in a faction. Click a faction name in the inspector to open its Relations entry.
- Town and player-built beds now show their effective healing bonus.
- The Overview window is taller to show more entries at once.
- In the Meitou interface, Ctrl-click squad portraits to open inventories side by side without changing your selection.
- Each open backpack sits beside its owner’s inventory. Closing an inventory while another is pinned no longer makes it reopen immediately.
- NPC and item previews now update as you drag the faction dye picker.
- Turn off Show mod information under Interface to hide the mod line in tooltips (#3054).
- Moved Sun size multiplier to the Lighting tab (#3066).

### Graphics and animation

- Fixed a Metal crash when rendering rain puddles (#3026, #3052).
- Vulkan now falls back to simpler lighting if it cannot set up foliage or debris rendering.
- Fixed indirect lighting on characters near walls and doorways, and shadows from off-screen lamps (#3073).
- Wet clothes and skin no longer look oily or plastic (#2297).
- Wind now affects particle direction and movement without making entire effects slide (#3065).
- Smoothed the storm in the Eye and distant vortex effects (#3084).
- Birds no longer get stuck nose-down in the ground at high speed or after a frame hitch (#3056).
- Characters turn their heads back after looking at something, and head turns stop when the animation ends (#3038).
- The title screen fight now shows weapons drawn from the back and sparks on parries. Sparks no longer build up while the fight is hidden (#3072).

### Mods

- Animation timing now respects mods that replace base or animal skeletons and animal meshes (#3021, #3079).
- The endorsed Lost Property Barrel port now uses its Steam title (#3061).

## v0.38.1

### Multiplayer

- Dedicated servers now replenish non-unique bar recruits after 24 in-game hours by default. Set `barRecruitRespawn` to 0 to disable it.
- Search active wars by name or faction and pending war proposals by faction. The list now scrolls to fit the visible entries.

### Gameplay and controls

- Numpad camera shortcuts now work only in free camera mode, leaving those keys free for normal gameplay.
- The debug menu's Clear corpses & limbs can now include player corpses for a single cleanup.

### Performance

- Engineers spend less time searching for materials when choosing between construction sites.

## v0.38.0

### Multiplayer

- Protocol 72 requires the server and all players to update together.
- Import a server save into a fresh world from the Host menu, RCON (`import`) or web dashboard. All player factions and clans carry over.
- Importing without faction relations now clears coalitions and wars too.

### Graphics and rendering

- New WaveWorks wind-driven ocean waves and coastal breakers by deseven, replacing the old FFT waves (#3013).
- Waves now appear three-dimensional from underwater. Fixed buoyancy in large waves and reduced stutter on first going underwater (#3048).
- Added the Water wave scale multiplier slider (applies live), 128/256 Water wave resolution (`--water-waves`) and Faithful water switching on Metal (#3013).
- Added opt-in FSR 4 upscaling from a player-supplied AMD library via the new FSR version setting (Auto, FSR 4, FSR 3.1; defaults to FSR 3.1) (#2973).
- Cached GI foliage structures stay alive through the character editor instead of rebuilding afterward (#3036).
- Item icons now render from full-quality textures rather than coarse streamed mips, and previously saved blurry icons are cleared (#3039).

### Gameplay and controls

- Sparring partners no longer cancel a match at the start to sheathe weapons or resume jobs. Allies stay out of the fight.
- Long-distance travel now follows roads waypoint by waypoint and tries road routes on loaded trips over 1000 units (#2970).
- Production buildings use the crafted item's ingredient counts unless overridden by the building's functionality (e.g. 1 Raw Iron per plate) (#3017).
- Outpost tiers count furniture saved without a town tag under the building's town, so research benches count properly (#3043).
- Furniture inside an empty closed house can be clicked from outside again (#3042).

### UI and audio

- ARRANGE now works in the loot window and its bag when viewing one of your own characters, including both sides of a squad trade (#3030).
- The Meitou UI Current Skill cell truncates the effective level like stat rows and tooltips instead of rounding up (#3023).
- Linux: preloads PulseAudio before OpenAL Soft so sound is no longer missing on some launches (#3020).

### Modding and Lua

- Added KenshiLua commands and bindings for character appearance, race swaps, stats and organic body part max HP (#2937).
- Added code-mod water surface queries (`WaterSurface`, `WaterAt`), wake foam (`LayWaterFoam`), `SetCarrierMotion` and `EffectAnchor.LitTranslucent` (#3013).

## v0.37.0

### Multiplayer

- Protocol 71 requires the server and all players to update together.
- Browse public servers in the launcher and game. Hosts can advertise with --public, --server-name and --public-port (#2707).
- Sort servers, pin favorites, see when you last joined or connect by IP. Listings show the correct player mode from startup.
- Choose server rules in the Host tab. Clan saves stay in Clans mode, and settings controlled by the host are marked in game.
- When Kenshi's base files differ, the join prompt recommends verifying or reinstalling Kenshi and lists actual mod issues separately.
- Clan owners can invite and remove members or transfer ownership. Solo recruits bring their assets and can choose which invitation to accept.
- Fixed clan headcount limits. Hosts can set how often bar recruits respawn with --bar-recruit-respawn.
- Withdraw pending coalition invitations or challenge another clan's fighter to a friendly duel until knockout. Hosts can disable sparring.
- Hostile clans and players in PvP zones see hidden gear by default. The hidename command also hides the admin's clan name tags.
- Hosts can multiply boss guards, respawn them and prevent stealth knockouts or kidnapping of sleeping unique NPCs.
- Bosses due to respawn after loading an empty home now return with a squad (#2887).
- Hosts can set separate healing rates for beds and bedrolls.
- Speaker icons appear overhead and in the voice HUD. Mute proximity voice from the chat bar.
- Walk-up conversations no longer freeze a server while waiting for a reply from an empty seat (#3001).
- Reduced server simulation and replication overhead. Admins can expand live statistics on the server page.
- Improved text contrast in Faithful multiplayer windows and HUD banners (#2991, #2992).

### Gameplay and controls

- Search crafting recipes and keep the hovered recipe's description visible (#2977, #2950).
- Squad members no longer circle path corners on open ground (#3008, #2578).
- Right-click orders now reach selected NPCs under player control.
- Slaver caravans collect caged player characters for transport (#2954).
- Picking a cage or pole lock counts as burglary against its owner even when occupied (#2943).
- Enable Gates stop shots under Fixes to block bolts and lines of fire through closed gates (#2949).
- Houses can no longer overlap other buildings (#2547).
- Mouse buttons now work for bound actions including chat, settings and photo mode (#2996).
- The Meitou squad dock shows the Eaten portrait indicator (#2947).

### Graphics and loading

- Loading progress tracks shader warm-up more closely and shaders compile in parallel to shorten the wait at 99% (#2985).
- Fixed lighting blotches, lamp shadows, hidden ceiling beams casting shadows and artifacts when zooming quickly (#2986).
- Reduced lighting costs for foliage and lamps on lower graphics settings.
- Characters stand more naturally on floors and in the editor (#2995).
- Adjust robot metal shine in the character editor and turn HUD rust grain all the way down to zero.
- Building outlines follow the ground under sunken structures (#2965).
- Building parts with zero chance stay hidden, fixing the floor mesh on Lively Bars stools (#2981).

## v0.36.0

- Multiplayer: protocol 66, a server and its players all need 0.36.0
- Multiplayer: coalitions with Coalition chat, N-to-N wars, four-tier access dropdowns, map pin filters, tactical pings and >50% boss loot claim
- Multiplayer: 12-slide Clans onboarding guide in the expanded MOTD join window (trade, PvP, boss loot, property, chat/voice, rules, recovery)
- Multiplayer: admin cheats for player-faction relations, clearing corpses/limbs, hiding player names and controlling NPCs
- Rendering: linear lighting pipeline, normalised PBR/GGX highlights, AgX tone mapping, single exposure and moonlight/night ambient lighting
- Rendering: analytic volumetric haze and sun halo (`Volumetric haze` switch) with an 8-band atmosphere LUT
- Rendering: six toggleable water upgrades (animated optical caustics, physical wave opacity, GPU-flattened terrain puddles) and underwater camera view
- Rendering: terrain-object blending (`Ground blend` switch from High) so sand and soil drift up the base of buildings, rocks and trunks
- Rendering: character GI gathered on part-fixed surfels (no per-pixel blotches), GI bounce intensity/saturation sliders and flicker-free radiance cache
- Rendering: full-view traced sun and grass shadows with light-through-grass coverage, isotropic penumbrae, daytime fires (`dayfires`) and lamp grass/specular shadows
- Animation & characters: full-body procedural IK (`ik` switch) for humanoids and animals on slopes, plus original body height scaling so boots no longer sink
- Physics: rigid-body decapitation physics so severed heads roll and settle naturally on flat ground and slopes
- Performance & startup: fix ~4-minute NVIDIA first-start shader compile stall, hide characters/items in closed buildings (`closedinteriors`), plus GPU/CPU render optimizations
- Gameplay & settings: bring back `Workers carry what no storage takes` (on by default, off in Faithful) (#2910); Faithful grass maps/range; run-only `--meitou`/`--faithful`
- UI: up to 270 player-faction portraits drawn one per frame (#2809); Meitou UI stat tooltips (#2869), lifted queue drag-and-drop (#2817) and Dialogue log scroll-lock (#2925)
- Multiplayer & Linux: join servers under Proton via bcrypt P-256 fallback (#2856); servers log taken ports and exit cleanly with code 8 (#2902)
- Code mods & Lua: multi-user shared furniture (`FurnitureUse`, `IFurniturePolicy`), synced mod clips, shot sound hooks (#2727), secret mod text settings and mod task MP orders
- Endorsed ports & Lua: endorse `Lost Property Barrel` and `Skill Level Up Info`; fix MoonSharp bare-local `for-in` bug and swapped `LimbState` enum
- Bug fixes: 27 additional reported issues fixed across gameplay, AI, navmesh, rendering, UI and multiplayer (plus fresh weather on load/new game)

## v0.35.0

- Multiplayer: protocol 63, a server and its players all need 0.35.0
- Multiplayer: 3D proximity voice chat over UDP/Steam (Opus, push-to-talk/VAD, mute, HUD; default radius matches Local chat 2250 / `--chat-local-radius`)
- Multiplayer: `#` chat prefix shouts in bold uppercase (1.1x in chat, 1.2x in speech bubbles); admin blue overrides Meitou yellow
- Multiplayer: `Offer to Pick Up` right-click option and HUD banner to let another player carry your character
- Multiplayer: per-storage `Shop stock` toggle to supply owned shops, and per-job `Haul to storage` reach toggle on production and hauling jobs
- Multiplayer: hidden equipment slots stay local to the owning view by default (`--shared-hidden-slots` shares them); fix eye tooltip and alignment
- Multiplayer: cut inventory open/item move latency, stop replica walk prediction snap-backs and prevent Tab squad cycle flicker
- Server performance & memory: bound navmesh tile-build scratch (cleared when idle), set `SustainedLowLatency` GC and throttle live nav builds on `--no-gpu` servers
- Gameplay: fix melee combat timing (weapon combat weight, initiative/yield, no-clip hits and swing-end waits)
- Gameplay: wild spawns count player-built towns so homeless squads and nests respect player bases (#2885)
- Gameplay: boss respawn supports unique animals and resets boss home loot and chests
- Fixes: `Hive Queens can eat` setting lets robot races with a hunger rate eat and fetch food (default on)
- Cheats: F10 adds `Free building` switch so the faction's sites need no materials
- Controls & screenshots: block furniture/site picking through visible interior walls; F8 / PrintScreen saves to the OS `Pictures/Meitou` folder
- UI: F7 hides speech and chat bubbles alongside the HUD; keep map focus and marker when opening from a location link; place inspector dock scrollbars in the right gutter
- Overview Market tab: building icons on house rows, sortable column headers, faster wheel scroll and house headers in All view
- Rendering: prevent terrain material cache shrink-and-regrow storms while travelling and reuse grass GPU compute kernels/scratch across resizes

## v0.34.0

- Multiplayer: protocol 56, a server and its players all need 0.34.0
- Multiplayer: per-player Clans character cap (default 10) and separate Co-op faction/squad size settings across host UI, CLI and config
- Multiplayer: remove server Meitou limit; highlight Meitou carriers yellow in chat with a tooltip (`--no-meitou-chat-highlight` turns it off)
- Multiplayer: `--listen-bind` server option and local client loopback binding; host menu save reports Saved or failed when written (#2752)
- Multiplayer: server announcements and join/leave notices draw in orange in chat; mod-sync restart rejoins via the original lobby or transport (#2749)
- Multiplayer: per-faction `Haul to storage` reach (Private/Ally/Public) for automatic picks of other clans' public storage (#2776)
- Multiplayer: Squad AI `Heal Players` option treats other players' downed characters without healing random NPCs (#2779)
- Multiplayer: per-faction hostile flags, alarm throttling, dialogue locks, Stealth KO retaliation and spot-meter sneaking vs rival clans (#2683, #2741, #2775)
- Multiplayer: offload animation, derived sounds/skills, walk prediction and hazard-only particles to replicas, plus server tick and replication optimizations
- Multiplayer: trade window shows item grades and tooltips (#2760); shop counters say why a click trades nothing (#2801) and hide Trade for solo hosts (#2739)
- Multiplayer: `Learn in place` reads each map record once per faction (#2789); fix shift-medic robotics, robot food fetching and duplicate mines (#2704, #2708, #2713)
- Gameplay: optional `Research town buildings` setting makes town-only buildings researchable; remove `Workers carry what no storage takes` (#2764)
- Gameplay: match original health/injury stat penalties across HUD, medical totals, lock cutting, splinting and stealth KO, plus 2x/5x XP budgets (#2792)
- Gameplay: unique bosses respawn with their wiped squad (#2820); animal inventory lists fill only their bag and vendor lists never drop as items (#2806)
- Gameplay: `Builders fetch all they need` gathers from every storage in one trip (#2805); carried characters forward orders to their carrier (#2796)
- Gameplay: bed sleepers take Pick Up (#2785), window drops land outside (#2783), top-shelf pickups stay on their floor (#2802) and chests no longer vanish (#2610)
- Gameplay: fix knockout wake sliding (#2748), healed stump blood (#2722), one-armed Weapon I (#2716, #2720), `StayInHome` clumping and indoor lamp hulls (#2498)
- Gameplay: looted money converts to cats (#2745), bolts stop at foliage (#2763), private seats block idle sitting (#2756, #2771) and filled bags stay out of grids
- Gameplay: fix doorless-home intruder exits (#2705), prison sentences across cages (#2757), null-faction bounties (#2754), tool drops (#2772) and bubble chains (#2755)
- Gameplay: Faction colour Apply works while paused (#2690); F10 adds `Discover all towns`, `1s build` and `1s craft`; level editor moves short wall pieces alone
- Navmesh: tile seams keep border heights and corners, interior joins weld to exterior and Delaunay flipping removes sliver strips (fixes Squin Watchtower)
- Navmesh: open-tube capsules keep interior ground (#2769), foliage cutters stop over objects (#2791), border doors join (#2744), gates pass routes (#2703) and Unstuck avoids traps (#2736, #2737)
- Animation & characters: fix blending, masking, preprocessing, looping and clip-length parity (synced in MP); add glowing eyes, skin micro-detail and wet-film breakup
- Rendering: DLSS auto-exposure stops progressive speckles on Transformer presets; FSR 3 frame gen fixes focus-restore pacing (#2762) and Linux hangs (#2777)
- Rendering & Metal: off-thread texture resizing, Metal upload batching, terrain material cache gating, macOS 14 GI fix and clean exit when no Vulkan 1.3 GPU is found
- Audio: `Machine volume` slider in Audio settings for working machines' hum and grinding
- Meitou UI: squad portrait hit flash, combat/hurt glow, pulsing names and optional status icons (healing cross, zzz; off by default with squad bar toggle)
- Meitou UI: restyled biome banner with top vignette and animated underline, combined armour in limb tooltips (#2835) and refined inspector stat spacing
- Meitou UI: clip pointer hits so scrolled-out jobs no longer eat Build clicks (#2829), `Shift`-click portrait deselect (#2730) and `FEEDBACK` button (#2765)
- UI & settings: HUD Edit Mode bar stays above docks (#2767), empty research canvas clears selection (#2818), Faithful custom-start preview works (#2738) and `Effective stat values` defaults on
- Settings & feedback: store `meitou.user.json` in `DataFolder`, migrate `fixColouriseAll` (#2690), hash custom save names (#2829), warn on modded reports (#2770) and launcher mod check (#2797)
- Code mods: `AddLookBulges` layered body-reshaping hook, `ISpawnCustomizer` pre-spawn hook, `UiRegistration.AddNameTagOverrides` and SavageBulldog's MP port endorsements
- Code mods: clan squad support for `SpawnIntoPlayerSquad`/`JoinPlayerSquad`, obedient slaves in `ConstructionSystem`, post-stumble `HeldBy` and bed-sleeper `Amputate`

## v0.33.0

- Multiplayer: protocol 48, a server and its players all need 0.33.0
- Multiplayer: servers keep one copy of each Meitou (extras become Edge Type 3; `--no-meitou-limit` turns it off), with RCON `meitous` and `returnmeitou` (#2660)
- Multiplayer diplomacy: Meitou HUD alerts peace, alliance and war offers with Accept/Decline buttons; alliance actions are clan leaders only (#2568)
- Multiplayer: clan outpost map icons upgrade by tier (#2689), Squads shows the server's faction cap (#2665) and mod-mismatch boxes scroll (#2684)
- Multiplayer: dual-sided shop sign spots (such as Stationhouse) face outwards (#2687), and Steam lobbies load `steamclient.dylib` on macOS (#2657)
- Multiplayer saves: keep clan campaigns, squad outpost locations and contract mission/target towns across loads (#2637)
- Custom start: live 3D preview of the selected character in its chosen race, gear and backpack, plus per-limb missing or prosthetic options (#2488, #2489)
- Custom start: Supplies tab for per-character items, Relations tab for faction standings, Map start-location picker and animal Age selector (#2484, #2485, #2486, #2656)
- Meitou UI: drag portraits in the squad dock to reorder (`Shift` swaps) (#2672), and fix Meitou inventory image boxes (#2645)
- UI: equipment hiding covers the limbs window so hidden prosthetics draw as natural limbs (#2667), and dragged windows stay clamped inside the viewport (#2677)
- Controls: `Alt` + right-click no longer takes all from living player characters, preventing accidental animal butchering (#2641)
- Fixes: `Slavers pay for slaves` sells without checking the slaver's purse (#2615), and `Freed slaves stay free` applies when unlocking shackles or cages (#2693)
- Gameplay: fogmen pole captives at their nests so Fog Princes eat them (#2642), and out-of-combat pursuit steers to receding targets (#2678)
- Gameplay: fix carried-bag hauling (#2675), own-cage pickup (#2670), indoor dismantle refunds landing under floors (#2662) and roof rain collectors (#2669)
- World: wild squads stay patrolling their own biome group (#2655), displaced nests no longer duplicate on load (#2653) and faction names with `/` save cleanly (#2661)
- Level editor: generators placed in an NPC town feed its power grid regardless of Town Owned (#2644)
- Rendering: Faithful water uses a graded lattice instead of a quad (fixes blocky AMD iGPU rendering) (#2664), and ocean waves refresh cleanly after inland trips (#2617)
- Rendering: DLSS falls back to TAA if NGX fails (#2630), character see-through pipelines are fault-guarded (#2596) and weather particle masks skip unchanged pixels (#2624)
- Settings: unusable graphics cards appear greyed out in the Graphics card list with the reason in their tooltip (#2623)
- Code mods: `LimbSurgery` API to amputate, detach and fit prosthetics (#2654), fitted prosthetics keep mod tags on save (#2658) and mod bolts support `TracerLength` (#2673)
- Code mods: display-side `AddPoseModifier` (#2695) and `AddCameraModifier` hooks (#2696), plus `AddTerrainDecal`, `AddTracer` and full-resolution particle opt-in (#2699)
- Code mods: `AddStatsContent` stats panel hook, `AddBuildingEventFeed` lifecycle feed and read-only input, environment and `ActiveDialogue` state on `ModFrame` (#2698, #2700, #2701)

## v0.32.0

- Multiplayer: servers send 15 updates a real second at every game speed, so 2x to 5x no longer multiplies bandwidth and encode work
- Multiplayer: protocol 47, a server and its players all need 0.32.0
- Server options: `--send-ticks` / `sendTicks` becomes `--send-rate` / `sendRate` (sends a second, default 15); an old `sendTicks` key stops the start
- Server performance: about 20% shorter ticks with 20 players (burying the dead, production sites, squad memory, publish, NPC look sweeps)
- Server performance: building the player updates takes about half the time (shared faction views made once, fills on the worker threads)
- Server performance: gate labelling reuses unchanged connection tests and takes at most half the threads
- Server memory: long-unwanted navmesh zones are dropped past a budget taken from the process's memory; the pre-bake stops at it
- Navmesh: a zone takes 2.5 MB of memory instead of 7.4 MB and the cache on disk is about 5 times smaller
- Navmesh: cached zones are rebuilt once after the update (new cache format); a server's first start bakes its towns again in the background
- Saves: files are streamed to disk instead of built in memory; autosaves are about 20% faster and the first save after a load about 40%
- Performance: single-player ticks are about 5% shorter from the same simulation changes
- Server log: a `tickprof` line after each `hub` line gives the ms a tick by phase and system
- Code mods: `ServerScaling.SendTicks` and `Welcome.SendTicks` are replaced by `SendRate`

## v0.31.1

- Controls: pressing middle or side mouse buttons while holding Ctrl, Shift or Alt no longer crashes
- Build mode: wall, gate and tower ghosts show blue facing arrows pointing outwards (#2647)

## v0.31.0

- Custom start: animals appear in the Race list with race-matched backpacks and closed humanoid gear slots (#2535)
- Character editor: `Reset` restores the race and gender's default head (#2625)
- Meitou UI: `Effective stat values` option (Settings and HUD Edit Mode) shows final modified stat totals in the inspector (#2495)
- Meitou UI: wrapped multiline edit boxes draw their caret, selection and click-to-caret position; native screens honour text colours (#2626)
- Meitou UI: newly drawn HUD text glyphs appear right away even while paused (#2633)
- UI: tutorial tips stay above open inventory windows so their close button takes clicks (#2621)
- Controls: side and middle mouse buttons (`Mouse 4`, `Mouse 5`, `Mouse Middle`) work as gameplay and window hotkeys (#2580)
- Controls: right-hold steering works inside open buildings, and foreign buildings no longer show door lock/close verbs (#2620)
- Feedback form: report kind selector, optional GitHub contact, always-attached anonymised logs, 100+ mods notice and hidden form in Meitou shots (#2603)
- Feedback form: multiplayer reports include camera location, navmesh shot and an anonymised server save (`--no-feedback-saves` disables saves)
- Gameplay: carried characters can be looted, traded with, bandaged, repaired and splinted without putting them down (#2591, #2594)
- Gameplay: lockpicking a cage triggers the captive's unlock dialogue from inside, fixing escapes and recruits like Espher in Tengu's Vault
- Gameplay: Peeler Machines kill stunned prisoners cleanly instead of stalling just above death (#2612)
- Combat: Attack Target and Attack Unprovoked orders work on conscious crawling enemies (#2602)
- Physics: indoor ragdolls and severed limbs collide with building floors instead of protruding exterior terrain and cliffs (#2606, #2607)
- Jobs: dragging a higher-priority job above an active haul or corpse fetch switches to the new job right away (#2597)
- Jobs: Shift-right-clicking an Item Furnace assigns a severed-limb hauling job (#2577)
- Economy: merchant purses are no longer overwritten down to guard wage amounts on daily rollover (#2574)
- Multiplayer: importing a save preserves clans, clan squads, lasting IDs, player bindings, house market and inn records (#2569)
- Multiplayer: multi-character starts wait for every starting character's appearance before opening character creation (#2590)
- Multiplayer: barter checks item-holder range per item and prefers the recipient's selected character (#2613)
- Multiplayer: hired mercenaries defend the hirer's outpost instead of another clan's closer outpost (#2579)
- Multiplayer: `--learn-in-place` right-click reads map items in trade stock, loot and storage (#2573)
- Multiplayer: town player-shops card shows only when both camera and a squad member are in that town (#2570)
- Multiplayer: non-host admins can view and edit any faction's relations in F10 and the dev console (#2567)
- Server admin dashboard: live 24-hour server load charts (world tick time and player update rate) above the world map, with a 1920 px layout
- Server admin dashboard: zoomable map displays player towns, owned city buildings, property lists and layer visibility toggles
- Performance: cut per-tick allocations across production, locks, sight rays and world objects for lighter ticks
- Rendering: guard building shader pipelines so driver faults fall back on the next launch instead of crashing at startup (#2599)
- Settings: save migrated `meitou.user.json` immediately on load so a later crash does not leave the launcher Graphics page locked (#2600)
- Code mods (API v10): custom turret and weapon shot API (`ModShot`, `GunTarget`, `GunAim`, `GunLineClear`, `GunXp`, `ModGun`, `DrawTurret`)
- Code mods: `IContainerSource.Refuses` applies to mod container main grids; `CharacterStats.Gain` takes an `ExperienceSource` and filters mod skills

## v0.30.2

- Performance: terrain shaders recompile only when the colour set changes, not every frame (7-15 ms render CPU per frame)
- Performance: background ticks at 3x and 5x speed no longer fall back to main-thread ticks on every other frame (#2543)
- Combat: combat XP uses the effective combat rating (encumbrance, gear, injuries), so overencumbered martial arts training works (#2518)
- Town corpse furnaces (e.g. Stone Camp) can be selected and used to dispose of corpses (#2520)
- Faithful UI: chat stays below inventory and other open windows (#2503); inn, lease, reclaim, gift and shop building buttons work (#2551)
- Meitou UI: Cats balance no longer cut off in the millions (#2539); dark labels like the storage `Max Capacity` stay legible (#2521)
- UI: long text in the Feedback form stays inside its box (#2549)
- World map: factions at exactly -30 relations show as enemies
- Feedback reports attach the player's settings (user folder hidden, multiplayer and feedback settings left out)
- Code mods: utility pills take clicks; Lua `down`, unconscious and `FactionIsAlly` checks match the simulation

## v0.30.1

- Rendering: replace terrain `nonuniformEXT` indexing with uniform tier sampler branching and add mip-copy barrier (#2557, #2559)
- Rendering: cap/reset bloated or stale pipeline caches, parallelize cold shader compiles and advance the loading screen past 81%
- Inventory: per-character equipment slot visibility toggles in both Meitou and Faithful inventory windows, saved and synced in multiplayer (#2550)
- Multiplayer: `--release-normal-speed` now defaults to off (#2542); Local chat tags use a more saturated green (#2553)
- UI: speed button hover tooltips stay clear of the `xN` speed tag
- Code mods: `MeitouUiApi.AddOverviewTabButton` adds toolbar buttons to any Overview window tab (#2555)

## v0.30.0

- Multiplayer co-op: every new joiner spawns a starting squad and opens character creation (#2545)
- Multiplayer: crafted weapons and armour record and show the smith's clan and its players in their tooltip
- Multiplayer: Town panel includes other players' outposts where your faction owns or rents a house; claimed ruins can be repaired (#2529)
- Multiplayer: other clans' name tags stay hidden inside buildings viewed from outside; `[Faction]` shows only for clans of two or more players
- Multiplayer campaigns: Upcoming Events lists only your clan's queued campaigns, and raids no longer wait to announce at offline bases (#2522)
- Multiplayer shops: town player-shops banner stays up while in town, names the town's owner and fixes unhovered outlines; signs hide with floor view (#2524)
- Multiplayer chat: unread channel tab highlights on hidden-channel pings, `[online]` labels in `@name` drop-downs and yellow `Server` names
- Multiplayer map: places shared in chat fade out after 5 minutes and clear when their sender leaves the server
- Server: dedicated servers limit client building gizmo moves to half the building's size; `--free-building-moves` lifts the limit
- Rendering: `Moving shadows` option keeps far shadows of moving characters and objects updated on Vulkan and Metal (#2533)
- Rendering: high-resolution terrain layer textures up to 8K with GPU visibility/mip feedback and dynamic VRAM sizing (#2525)
- Rendering: floor view hides building flames (campfires, torch posts) on hidden floors, and overlay shaders are disposed cleanly at exit
- Performance: lower per-tick allocations, faster save blood cleanup, cached shop signs and lighter server ticks (#2528, #2530)
- Cheats: native F10 Faction relations debug window replaces the old overlay (#2537)
- UI: emoji entered with `Win+.` arrive intact instead of being mangled
- Fixes: Rescue wakes sleeping squad members out of bed (#2526); lockpicking a prisoner post no longer plays the prisoner's tied pose (#2532)
- Code mods: `MeitouUi` HUD registrations now work on Vulkan (#2538); `CharacterSurface.SetValue` adds per-character values for surface hooks (#2546)

## v0.29.0

- Multiplayer inns: rent beds, chests and bed+chest combos from other players
- Multiplayer shops: pick shop signs with live wall previews (`Alt` lights them), and browse Market tab icon previews and stock dialogs
- Multiplayer shops: town player-shops banner with shop count, hover list and building outlines in towns and outposts; shop windows show the shop name
- Multiplayer public use: mark production buildings and storages public (`Access` toggle) so any faction can use, inspect and build from them
- Multiplayer trade: barter includes equipped gear and backpacks, groups stackable items, filters to characters in range and fixes initiator edge cases
- Multiplayer chat: `@name` player drop-down (sized to fit in Faithful UI), monospace `[G] [hh:mm:ss] Name` lines, channel tooltips and blue admin names
- Multiplayer chat: `@location` links open and mark the map (click to pin), and Global/Faction chat bubbles use channel and mention colours without `[Admin]` tags
- Server options: `--per-player-vendor-cats` (per-faction trader purse), `--max-houses-per-town` and `--chat-local-radius` (default 2250)
- Server RCON and admin: `respawnvendor <town>`, `reclaim` (by player/town), `ruin`, factionless-town admin reclaims and F10 `Log out of admin`
- Server fixes: "tried to spawn inside walls" goes only to the town's owner; wiped shop squads survive clear-up and save/load for vendor respawn
- Multiplayer fixes: recruits join an orderable squad, selection keeps last known panels without stale walk paths and dissolved clans leave the Faction tab
- Multiplayer fixes: `--learn-in-place` reads maps where they lie (including from trader stock for their price); F10 Research shows unlocked hidden techs
- Combat: Attack move (hold `X` + right-click ground, works while paused, red marker, skips caged or downed targets)
- Built-in mods: Erei's Copper Ore Drills I-III built in under the original mod IDs (`Advanced` toggle, on by default)
- UI: colour emoji in chat and UI text (both UI modes), HUD Edit Mode bar dodges the pointer and the chat dock gets its own opacity stepper
- Character editor: two-column race and subrace grid picker opens under the race card and shrinks to fit above the buttons
- Fixes: order-opened town and other-clan machines open their window (#2510); Crafting tab item descriptions are translated (#2513)
- Fixes: box-select inspect skips characters behind buildings, centered loading screen text and limited cliff layer depth where no mesh carries it
- macOS: window and UI fixes, macOS key symbols, improved loading indicator and dock load progress

## v0.28.2

- Server RCON: cheats for players and their characters (stats, skills, limbs, health, money, research, kill, remove, teleport, give items)
- Server RCON: spawn characters (also straight into a player's faction), items on the ground or into containers, explosions and relations
- Server RCON: time, speed, weather, property hand-over, building and clan restart; works while paused, logged in the Admin history
- Server RCON: `give --equip` fits robotic limbs onto stumps; F10 spawns of a server admin in the player faction join their own clan
- Multiplayer clans: characters fight alongside allies again, and relation checks use the clan's faction (#2508)
- Multiplayer clans: accepting a faction invite brings your characters, also from the banner or as the faction's only player (#2497)
- Multiplayer: recruiting into a shared faction works (#2494); hired mercenaries recognise their allies (#2493)
- Multiplayer: a knocked-out sneaking character no longer shows as stealthed (#2505)
- Fixes: crashes from UI textures freed while in use (#2502, #2504)
- Faithful UI: Clan tab buttons show light text on dark buttons (#2490)

## v0.28.1

- Multiplayer chat: `hh:mm:ss` time on each line, `@mentions` marked for everyone, `@location` shares your map position and `/help` lists commands
- Multiplayer trade: Meitou-styled trade banner and window listing every squad character and item, with drag-and-drop offers, stats and building info
- Multiplayer clans: closeable HUD banner for faction invitations; a clan's last player joining another clan brings its money
- Multiplayer map: other members' squads show yellow, other players by standing (red at war)
- Multiplayer camera: the leash is on by default with admins exempt; `--no-camera-leash` replaces `--force-camera-leash`
- Multiplayer fixes: HUD Restart button takes clicks, campaign announcements start for remote players and own houses offer no reclaim (#2479, #2487)
- Server admin dashboard: chat times, mouse-wheel map zoom and faster map, player and chat updates
- Cheats: F10 Research window with per-faction unlock, forget and reset
- Interface: `No animations` option; `Highlight idle portraits` is off by default
- Combat: melee swings no longer hit carried or imprisoned characters (#2478)
- Fixes: peeler blades spin while peeling, broken doors cannot be lockpicked and exterior fixtures keep their locks (#2477)
- Fixes: the world resumes when a message box closes by its button; editor-copied buildings keep their level state

## v0.28.0

- Multiplayer (experimental): Co-op and Clans over UDP, TCP or Steam P2P with Steam lobbies, Rich Presence, friends' invites and `meitou://join` links
- Multiplayer: in-process join, host and leave back to title, auto-rejoin on drops, first-open username prompt, signed key identity and allowlists
- Multiplayer: SHA-256 mod parity handshake with automatic Workshop sync, native Host/Join and Host menus, and local save/load disabled while connected
- Multiplayer clans: separate player factions with Clan tab, invites (right-click or search), squad control delegation and leave-faction squad picker
- Multiplayer diplomacy: player alliances, war/peace treaties on Faction tab rows, war announcements and claimable ruins
- Multiplayer outposts: default clan outpost names, scoped raid notices, town building renaming with reset and debug faction names
- Multiplayer PvP: optional Mutual War (`--mutual-war`), configurable PvP zones (`--pvp-zone`, Bast default) with notices, and peeler exit / war lockpicking
- Multiplayer trade: player-to-player barter with colorful HUD offer alerts and standalone trade window
- Multiplayer shops: configurable player shop counters with icons, catalog buy orders, quality filters (min or exact grade) and Market tab
- Multiplayer real estate: house market, admin town houses, outpost house sales, clan renting (daily rent, notice, eminent domain) and property gifting
- Multiplayer chat: Global/Local/Faction chat dock with speech bubbles, `@name` pings with Tab completion, channel filters and Overview chat history
- Multiplayer map and HUD: map pins with visibility and cursor coords, Players window (`O`), `Player tag range` slider and hidden sneaking rival tags
- Multiplayer clock: speed voting with voter counts and tooltips, auto-unrequest 1x out of combat, and admin pause or Shift+click forced speed (#2335, #2446)
- Dedicated server: `--server`, `meitou.server.json`, GHCR Docker image (`meitou-server`) and Source RCON (`--rcon-port`, `--rcon-bind`)
- Server admin dashboard: password-protected HTML panel with live player map, searchable character history, confirmed save/load and `/announce`
- Server moderation: kick, ban (file-backed), mute, personal ignores, F10 admin login (`[Admin]` tags) and `/unstuck` with foreign town protection
- Server admin tools: remote Edit characters, Heal/Damage/Remove limb/Resuscitate cheats, admin-only Pick Up and all-clan world map visibility
- Server rules: `--max-players`, `--pause-when-empty`, `--motd`, `--freeze-offline`, `--no-offline-raids`, `--offline-cages-open` and `--force-camera-leash`
- Server options: `--interaction-time`, `--learn-in-place`, `--no-takeovers`, `--no-player-shops`, `--reclaim-notice` and `--no-landlords`
- Server respawns: `--daily-restock` (trader countdown), `--vendor-respawn`, `--boss-respawn`, `--nest-respawn`, `--loot-respawn`, `--unique-respawn`
- Server blueprints: lost one-time blueprint recovery option (`--blueprint-recovery`)
- Multiplayer scaling: near/middle/far cadence, background navmesh pre-bake (`--nav-prebake`), scaled top-speed budget and offline logout (#2394)
- Multiplayer visuals: articulated client ragdolls, interpolated door openings and stable character looks across pause keyframes (#2396)
- Multiplayer per-seat: per-seat trade, dialogue, animal/slave trading, research books, tutorials and scoped finish sounds (#2337, #2459, #2466, #2467, #2475)
- Multiplayer fixes: coop first editor, join camera, follow jobs, pinned bags, rival building panels and clan saves (#2336, #2339, #2400, #2438, #2453)
- Multiplayer stability: wrapped looping clip times, guarded replica reads, hidden Faithful chat in modals and client feedback (#2448, #2450, #2461, #2462)
- Meitou UI: GPU-rendered Meitou HUD and modular HUD Edit Mode (`Edit HUD` key) to drag, snap, scale and hide docks with saved layouts (#2239, #2308, #2468)
- Meitou screens: rebuilt Main menu, Loading screen, Pause, Settings (with docked Graphics), Overview with node Tech Tree, Inventory and Prospecting (#2239)
- New game: Custom Start squad builder (per-character race, stats, skills, gear and tech) and reusable World Settings profiles in New Game and Import
- Load and Save: merged Load/Save/Import dialogs with save screenshots, playthrough folders, folder rename, sortable Days and play time info
- Character editor: Meitou bar scene as default, native Import Character dialog, color picker and faction dye with live item and NPC previews (#2299, #2303)
- Character editor fixes: vanilla idle-stance order, fixed race arrows, race stats scrolling and translated hair labels (#2304, #2320, #2330)
- Stats and HUD: native Stats window (XP hairlines, deltas, race badges, scrolling panes) and skill level progress fills in the inspector (#2177, #2220)
- HUD polish: `Highlight idle portraits`, job drag-reorder, red stuck-job markers, collapsible outpost card with tier tooltips and Rename restored (#2164)
- HUD controls: drop items on Meitou portraits, right-hold portrait menus, Paper/Colour health bars and missing-limb X (#2180, #2193, #2375)
- HUD polish: clickable floor/speed readouts, live hotkey tooltips, sticky portrait cells and formation chips (#2209, #2216, #2219, #2420, #2421)
- UI fixes: pixel-snapped edges, CJK wrapping, top-surface tooltips, immediate Faithful tooltips and click-release buttons (#2150, #2163, #2208, #2217, #2381)
- UI fixes: edit carets, modded rib-cage bars, pointer capture release, progress fills and squad-drop crash (#2210, #2259, #2302, #2346, #2377, #2387)
- UI fixes: centered squad dock, Faction preview FOV and clickable Faithful clan name box (#2413, #2414, #2463)
- Build mode: native Meitou build menu (Grid/List), 3D gizmo with rotation ring, flip and Grid Snap, `Ctrl+Z`/`Ctrl+Y` undo/redo and furniture moving
- Build controls: `Ctrl`/`Alt` height and slope preview adjustment, forgiving right-click ghost pickup and cached build search/grouping (#2268)
- Build fixes: indoor ghosts match floor slope, building in ruins works, gate-top light builders and door repairs (#2148, #2200, #2307, #2406)
- Build fixes: outdoor machines require outdoor access (no through-wall reach) and upgraded buildings refresh ground shapes (#2137, #2156)
- Level editor: Transform window and 3D gizmo to move and rotate buildings (keeping container contents across zones), player outpost assignment and key fix
- Combat: crossbow shooters drop melee defence while shooting and roll template grades; chest-before-stomach hit/heal order and ally skips (#2354, #2360, #2401)
- Combat and health: vanilla starvation KOs, coma recovery, off-screen KO timers, hungry-bandit aid, Attack All guard and `Healing rate` slider (#2141, #2440)
- Stealth: sight-based stealth KO with spot-meter fallback, sneaking quick-click KO on standing slaves and escaped/ex-slave spotting (#2212, #2229, #2464)
- Crime: player crime witnesses, Terrorism for carried slaves, NPC culprit callouts, raiser-town alarms, fixed theft rules and Shoo events (#2143, #2147, #2352)
- Slavery: lockpick while carrying, Lock/Unlock on empty cages puts bodies in, usable first-capture and locked copied shackles (#2111, #2201, #2327, #2365)
- Slavery fixes: character/renamed-faction owners, immediate escaped status when freed, cage floor hiding and escape fixes (#2144, #2146, #2264, #2305, #2460)
- Raids and towns: raids draft homeless squads first, town homes fill once, shoppers buy from counters and patrols avoid empty sea sectors (#2161, #2213)
- Town AI: NPCs bash blocking locked gates, home guards claim posts, town doors keep squad locks and hired squads split `Owns` (#2135, #2170, #2222, #2353)
- Medics and beds: medics skip town carried patients and bad prisoners, L-rest counts as idle and threatened sleepers free beds (#2132, #2174, #2187, #2404)
- Jobs: clean corpse disposal, restored intruder jobs and job order, and machines holding their opener while open (#2116, #2166, #2237, #2238, #2265, #2371)
- Seating and tasks: seated NPCs hold seat tools and clear stale poses, campfire crouching, home-seat walks and Training goal text (#2182, #2196, #2349)
- Fixes: `Kick with an arm out`, `Sleepers lie along mod beds`, `Animals get out of bed to fight` and `Squads relax with their leader` (#2129, #2189, #2203)
- Fixes: `Shop restock clears all containers` and `Floating text only nearby` (#2192, #2262)
- Production: `Workers carry what no storage takes` lets operators at full output keep working without matching storage (#2428)
- Advanced tweaks: optional `Dye all colourable player gear` (off by default), plus `Big head mode` and `Bobblehead wobble` (#2223, #2228)
- Movement: cleaner walker contact, pop-point stops, stair corners, immediate follower repathing and caravan slopes (#2115, #2149, #2151, #2166, #2202, #2386)
- Ragdolls and navmesh: woken bodies land on ground, calm carried animal ragdolls and carved interior furniture holes (#2118, #2240, #2274)
- Navmesh: wide wall-ramp portals, walkable mesh upward faces, matching border seams and loaded long routes past 8000 units (#2202, #2362, #2382)
- Crafting: research-unlocked weapon types at smiths, `Crafted by` smith names, paused crafting queue drags and stale repeat guards (#2117, #2139, #2389)
- Trade: bought and unique items stack cleanly, expanding trader grids and 10 s restock block after leaving (#2211, #2294, #2314)
- Inventory and tooltips: map known-location lines, shackle lock-state tooltips, loot after character switch and resized bags (#2173, #2269, #2291, #2369)
- World: vanilla off-screen immunity, preserved fallen/wounded squads, off-map racial healing and live research stock (#2145, #2175, #2469, #2470)
- Saves: resilient save/platoon loading, tick-1 towns, loading-squad fight skip and living save counts (#2277, #2284, #2292, #2390, #2434, #2441, #2445)
- Localisation: Eyegore same-race fix, 0-weight race fallback, gendered endings (RU/DE/ES/FR/PT_BR) and translated building names (#2157, #2199, #2281, #2437)
- Graphics performance: sharper terrain normals (no deblock, file mips), SIMD `WorldLamps`, render-job posing and cheaper modded ticks (#2332, #2442, #2443)
- Graphics visuals: `Near tree fade` slider/photo toggle, carried lanterns at rest, rooftop floor hiding and fixed interior masks (#2114, #2160, #2343, #2358)
- Graphics stability: grass store resize and zeroed freed slots, AMD culling/mask flicker fixes, sky fallback and HDR save previews (#2094, #2142, #2215, #2218)
- Camera and input: modifier key chords on bindings, `Highlight range` slider, Continue-save menu scene and sunken interior camera (#2331, #2342, #2350)
- Debug tools: new Spawn window (search squads, characters, animals and non-real factions) and held-item placement/deletion in Debug Items (#2162)
- Platform: `--no-gpu`, `--utf8-names`, Windows ShadowPlay `RT_VERSION` patch, Vulkan startup diagnostics and macOS/Metal fixes (#2154, #2159, #2168)
- Code mods (API v9): UI-free contract in `Meitou.Simulation`, `ModContext.RegisterCommand<T>` and replica snapshot extras for multiplayer (#2403)
- Code mods rendering and carriers: `PostTexture` on `PostPass`, `ModFrame.HiddenCarriers` floor-cutting and carrier system fixes (#2110, #2120, #2368)
- Code mods simulation: `IProductionHold`, town building damage/ruin hooks, speed/job hooks and animal part-multiplier healing (#2133, #2167, #2424, #2430)
- Code mods observers and status: character-loaded and placed-town lifecycle observers, status effect tags and HUD state priority (#2122)
- Code mods UI: mod window tabs, custom item slots and rich Character Editor rows (#2158, #2373, #2383)
- Code mods UI hooks: clickable `UiBuildingRow`, `UiBuildingAction.Priority`, popup overlay and Meitou map tab input routing (#2184, #2186, #2194, #2456)
- KenshiLua: tick-stepped Lua execution with script commands, thread-safe settings, main-grid reach, `BaseName` lookups and unified enemy checks

## v0.27.0

- Combat: vanilla combat animation cancelling, MA dodge hold, combo stop frames, disengage dead-time and layer cross-fades
- Combat: blood loss and starvation kill only past the limit (-100), and 0-weight body parts stay out of hit rolls after healing (#1937)
- Combat: player crossbowmen keep targets within crossbow range on Hold, and full sense blocks evict the farthest bystander first (#2041, #2042)
- Stealth and AI: knocked-out or idle lookers drain spot meters; arrest and Assault fights replan cleanly when no target is chosen (#1957, #1970, #2004)
- Raids: gate assaults walk to the bash spot, advance past open outer gates to shut inner ones, and skip unreachable gates or walls (#2026, #2059, #2078)
- Fixes options: "Followers fight back", "Kidnappers are fought", and "Freed prisoners always thank you" (#2057, #2060, #2062)
- Guards and crime: static guards stand outside town doors, home guards claim posts on arrival, and bail lists check town cages (#1966, #2003, #2029)
- Crime and slavery: crawling characters can be lifted and arrested; spawned slave squads enable Obedient Slave and slaver goals use status town (#1953, #1955, #1956)
- Slaves: freed slaves split off and flee instead of idling or re-entering cages; fog poles keep their slave owner (#2054, #2097)
- Towns: player towns reach levels 2 and 3 with level-based map markers, and secure-bedtime residents lock up before sleeping (#1945, #1992)
- Formations: right-drag formation placement and per-squad shapes (Advanced settings); formation moves turn on arrival; random formation clears the leader (#1994, #2012)
- Following: blocked or distant followers request short paths immediately, end on the leader's floor, and aim at the leader over missing surfaces (#1951, #1980, #1981, #2051, #2052)
- Medics and robotics: medics sheathe weapons on arrival and stop false kit warnings; Robotics repairs only robots (#1946, #1962, #2006)
- Jobs: Throwing out and Intruder out show proper names in the jobs list, and Throwing out keeps carried bodies outside towns (#1943, #2001)
- Training: carried, ragdolled, bedded or caged characters gain no movement XP; periodic movement and sneak XP updates keep high-level gains (#1940, #1968)
- Production: Meitou option "Haulers carry full loads" (Faithful keeps 5 per trip); operators stop at empty inputs nobody can fill (#2084, #2099)
- Crafting and power: crafted armour charges its own ingredients per section; repair beds scale by condition and power share and draw power only while occupied (#1997, #2103)
- Stolen and loose items: player storages and benches clear stolen marks, stolen goods still stack after town unload, and loose items clear on zone unload (#2037, #2066, #2070)
- Actions and looting: tool lock-cutting animates at picking rate, sitters stay on their chair's floor, and looters only wear armour with part coverage (#2024, #2090)
- Building: wall/gate lines close on snapped ends, builders hand off full loads in one trip, interior ghosts match floor slope, and steep stairs are clickable (#1942, #1999, #2014, #2089)
- Interiors: builders, machine operators and town NPCs work indoor targets from inside their room; interiors group by parent building (#2033, #2038, #2061)
- Navigation: sliver doorways and narrow portals stay walkable, border seeds stop trapping guards, stranded walkers leave ridges, and water paths charge travel time (#1971, #1974, #1995, #2039, #2104)
- Dialogue: ambient roots hold their speaker silently, arrival banter picks the best-scoring line, and word-swap tokens use the speaker's state (#2019, #2028, #2101)
- World and saves: desert homeless squads turn over properly, dead or emptied platoons no longer stall loading, missing town states no longer multiply shop squads, and saves seed runtime buildings into the navmesh before loading zones (#1969, #1975, #2047, #2071)
- Stability and platform: streaming threads run at normal priority to prevent GC freezes, non-finite ragdolls are skipped, and Linux tracks Steam play time via `libsteam_api.so` (#1949, #2087, #2106)
- Camera and streaming: camera uses the original 45-degree vertical FOV; streamed objects, plants and grass fade in over 0.5 s with shadows, and buildings appear whole once textured (#2021)
- Terrain: rock/cliff relief works again over faster baked height pages, far normals use BC5, 16x terrain anisotropy, bandless material blending, and saved texture quality applies at boot (#1939, #1993, #2088)
- Foliage and presets: grass coverage clamps to 1 and Low preset keeps nearby boulders from turning into billboards (#2044)
- Shadows: traced sun and lamp shadows work without GI, traced sun caches terrain/objects/plants per tile (with refit on Vulkan and height-patch updates), hybrid mode folds into Traced, and Faithful keeps hidden floors casting (#1972, #1977)
- Lighting and GI: crowded lamp grids drop farthest lamps instead of going dark, lamp tile atlas grows on demand, player lights in owned town buildings work, room GI uses its own grid, and Adaptive exposure defaults to 1.2x strength instead of 1.7x (#1984, #2017, #2046)
- Fires and particles: building fires burn after menu loads and at Low particle density, keep original rhythm and core colour without flat log boxes, and sparks, rain and bolt tracers draw after upscalers (#1988, #1991, #2022)
- Characters and outlines: armour clipping ignores top arm parts and tucks leg prosthetics under trousers; portraits match vanilla sliders and ignore mod tints; interior furniture and building outlines align properly (#1964, #2018, #2077, #2105)
- GPU compatibility: aligned character visibility buffers, disabled character visibility buffer by default on Intel GPUs, and split optional high clouds out of the default sky shader (#1954, #1960, #1973)
- HUD and building panels: building, power, generator, battery and craft panels match vanilla DatapanelGUI layout, tick buttons, dark item cells, weapon names and Craft tab order; non-vanilla Rename button, Output line and stock counts removed (#2081)
- Text and stats: crisp hinted text alignment in Meitou UI, scrolling HUD stats panel, and skill labels wrap only when needed (#1938, #2064, #2091)
- Character and item panels: medical panel orders chest above stomach and shows Hunger for hungry robot races; bounty panel hides on buildings; uncovered armour hides grade/resistances (#2031, #2068, #2080, #2093)
- UI and settings: immediate research queue drag updates, mouse-wheel face/hair/beard cycling, localised prospecting, fewer false Mods warnings, removed Show Squad XP, and compact action log on by default (#1976, #2027, #2049, #2063)
- Code mods (API v6): live ground paint, biome and area map patches (`context.Maps`), saved per save (#2072)
- Code mods: keyed stat/body/trait modifier table, wider wear rule, dialogue context and custom tokens, and speech bubble options/chains (#2005)
- Code mods: crime endings, raid outcomes, native bounty payments, custom character panel status/values, and scaled stats-column lines (#1938, #1941, #1987, #1989, #2010)
- Code mods: right-drag formation tracking, `SquadFormationSlots`, formation moves, `ModFrame.Held`, and guest residents in player towns (#1944, #1965)
- Code mods: `JobWork` fallback, custom job labels, `UiNode.ImageAngle`, object outlines, stealable containers, `PlacementAsk` footprint shape, and `GroundItems.Move` (#2100, #2105, #2107)
- Code mods: look-extras body replacement, per-mod item marks, five hooks covering missed cases, cleaner runtime building replacement, and matching foliage cutter heights (#2020, #2053, #2076, #2079, #2095)
- KenshiLua: `camera.worldToScreen`, `input.isKeyDown`, per-mod settings on Settings > Mods, and `SafePath` blocks symlinked folders (#1887, #2045)

## v0.26.2

- Residents staying home at ruins with camp furniture (such as Hub squatters) no longer loop back and forth on outer pieces (#1936)
- Emissive lamps without vertex tangents (such as Spotlight and Gas Lamp) glow properly again

## v0.26.1

- Slavers no longer loop dropping and picking up woken shackled escaped slaves (#1933)
- Slave and prisoner hunger stops at its free-food floor instead of flickering Starving (Steady slave hunger, Fixes option) (#1931)
- Gate and town guards keep their posts across idle gaps and save loads (#1929)
- Cage and disposal finders check the host building's ownership, so roaming slavers use allied slave shops over neutral police stations (#1923)
- Characters within 300 of a town's nearest gate count as in that town (#1932)
- Residents on a roof count as inside the building so Staying Home does not loop; NPCs no longer stall in Moving without a path (#1922, #1927)
- Chinese settings call the Faithful look 原版 and the original game 原版游戏 (#1925)
- Armour tooltips show Dexterity effect, Fist protection, Melee defence (and combined attack/defence) and Perception bonuses (#1934)
- Code mods (API v5): runtime terrain patches (`context.Terrain`), saved per save, updating navmesh, physics, terrain and foliage (#1930)

## v0.26.0

- Combat and raids: raids assault gates and walls (goal 270); melee is blocked across shut gates and unreached gate targets are dropped; combat bands and crowded attack slots no longer stall attackers; goal fights end when no target is chosen, leave jobs/treatments first and close in past 50 m; crossbows aim at animal hull centres (#1851, #1906, #1909, #1915)
- Guards and towns: guards spread across unheld home guard posts without clustering, keep their home gate post across town duty and drop ruined gate posts; town turrets show gun stats, ammo and power when selected and gunners take the turret stance; Remove Intruder drops outside town gates and keeps carried intruders when Stand Still preempts; bounty guards take handed-over bodies even when cages are full and snatch conscious carried bounties (#1817, #1820, #1827, #1852, #1866, #1889, #1890, #1908)
- Slavers and slaves: roaming, regenerated and wild squads spawn their planned slave squads following their masters; newly enslaved NPCs obey their master; player-faction slaves released via Set Free keep Obedient Slave under FreedSlaveFix; slaves caught lockpicking are tagged escaping instead of booked for Burglary (#1816, #1826, #1900, #1901)
- Jobs, movement and AI: animals set to bodyguard keep following with jobs off (Animal bodyguards keep following, Fixes option); haulers deliver carried output before taking more; staying-home plans finish and redraw furniture after commitment ends; right-click orders regroup and non-move tasks leave speed groups; movers run under threat, on carry-out-of-town, and for NPC first aid, lifts and smashing, while looting walks; sense fades clear counts only when empty; robot repair orders use FirstAidRobot (#1812, #1818, #1819, #1853, #1878, #1898, #1910)
- Dialogue: talk past ambient speech (Talk past ambient speech, Fixes option) and talk to hostile diplomats (#1899)
- Crafting and research: workbenches list only learned item recipes, name required tech levels on red rows, hide descriptions on hidden recipes, and honour `output per day` speeds; Item Furnace shows Total Metals and Active below the progress bar; research prerequisites must be finished or queued, and queues with a research ahead of its prerequisite can be reordered (#1797, #1804, #1828, #1829, #1861)
- Building and construction: engineers finish furniture saved just below the room floor; door Repair orders persist until full progress at the door's floor height; snaps-to-foliage buildings such as Ore Drills tilt to slope; queued indoor furniture uses 3D footprints (#1811, #1903, #1904, #1907)
- Navigation and zone loading: roads join only where their ends touch; zone borders claim polygons within seed distance and keep pruned regions only along unloaded borders; zones walked into always finish loading; partial inner seams check the full edge and doorless interior lobes join along the hull (#1860, #1864, #1871, #1891, #1892, #1913)
- World, weather and bodies: wild nest fixtures survive player building sync and cannibals retreat to nests; artifacts sort towns and entries descending as the original; Venge lasers stop at 23:00; dust medical penalties clear at the start of weather updates; slow hunger settings accumulate sub-ULP drain without stalling (#1854, #1855, #1902, #1916, #1919)
- Saves: towns saved in a removed mod's version keep their version and residents for the mod's return; off-screen fights skip dead squads so carried corpses reload; ground bag items keep `backpack_content`; research repetition copy ids map on load and save (#1810, #1813, #1880)
- Loading and rendering: squad portraits, build-menu pictures, water reflections, terrain resolve and see-through pipelines prepare under the loading screen so lifting it or turning the camera no longer freezes; object vertex buffer slack and LOD guards stop building flicker; hybrid tone map and grade contrast preserve dark values; held-ground ruins terrain gets indoor GI fill and room exposure; title screen no longer drops staged plateau and buildings when `CLiff_Curved.mesh` is missing (#1857, #1884, #1886, #1905, #1911)
- Lights and Vulkan: switched-off player lamps and their glowing shades go dark; indoor lamps no longer light ground outside walls with lamp shadows off; integrated GPUs with 512 MB or less device-local memory keep character and world textures (#1799, #1805, #1874)
- Characters and audio: trousers under a coat keep parts above the waist or below the hem; posing a rig with a shape made for fewer bones no longer throws; animal alert voices play when senses find a threat after none (#1814, #1832)
- UI and settings: selecting a character with a pinned inventory raises it and the inventory button closes it; trade opens with the talker's inventory after a selection change; no attack pointer on a hostile quick right-click cannot order (such as a caged hostile with only animals selected); squad portraits' Key light uses neutral lighting; character editor standing bar figures keep clear of seated ones and the feedback button clears the Hair tab; crossbow velocity and crossbow/turret ranges follow the Speed units setting; mods' loading screen pictures are shown with a per-mod toggle on the Mods page (#1793, #1794, #1842, #1856, #1867, #1912, #1914)
- Simulation and console: simulation math is correctly rounded so scripted replays hash the same on Windows and Linux; `spawn-at` in the player faction joins the player squad as a player character (#1656, #1896)
- Code mods: bed filters (`IBedFilter`) admit NPC beds and `BedSystem.PlayerBedRent` is removed; custom skill groups get their own stats heading with scrolling columns; held-state notices report how and by whom a hold changed; `SkeletonRig.WithExtraBones` appends mod bones while keeping clips; `EffectAnchor.OnBlade` and `ModContext.DrawnAt`; `replacesScripts` lets a port replace KenshiLua scripts; stackable underground view, camera bounds and exposure overrides; custom values beside the character panel's status (#1798, #1801, #1824, #1835, #1882, #1883, #1897, #1917)

## v0.25.0

- Stealth: a staggered failed KO no longer restarts, so the target fights back; a landed blow on a sneaking victim ends its sneaking (#1792)
- Slavers and slaves: slavers and guards take a handed-over body from its carrier, so it can't be picked up and sold again, and don't offer to buy a body already sold; slave processing fills the worker's free slots first and leaves weapons where the faction allows armed slaves (#1784, #1791)
- First aid: NPC medics stop treating a patient who fights or no longer needs them; Shift+Medic also adds Splint Rigging (#1788)
- Saves: a killed NPC whose body left the world leaves its platoon and no longer comes back knocked out (#1783)
- Towns and camps: gate guards stand on the original's four gate posts, facing out; a residents' camp piece on its home is drawn with the home's open interior (#1775, #1790)
- Building and jobs: an upgrade that owes no materials finishes (Fixes option, Hybrid Stone Mine II); Shift on a quick right-click loot adds the Foraging animals job (#1778, #1786)
- Squad tabs pulse when a member away from the camera is attacked, with the name still readable; portrait danger reads the threat to that character (#1779)
- Characters: the armour clipping fix is on by default (a saved off is turned on) and no longer pushes clear of hidden skin; heels mods' non-ASCII subfolders are skipped, as the original does (#1777)
- Settings: Full screen offers Window, Borderless and Exclusive, Resolution lists the monitor's modes; new audio Output device row, and a change of the system's default device is now followed; storage put/take priorities only in the Meitou UI
- F10 tools: Edit characters lists the inspected NPC; Rebuild navmesh zone rebuilds the zone under the camera, and a rebuilt mesh is always republished
- Data folder: the game keeps its settings, saves and caches where the launcher points MEITOU_DATA_DIR, so they follow a moved install
- Code mods (API v4): carriers, moving meshes, generated sounds, world objects, windows, navmesh shapes, ground types, order takers and foliage collision; equipment slot labels; a lost limb's notice says how it was lost; a mod's carrier of the guard's own squad still lets go of a handed-over body; RE_Kenshi mods can declare "MeitouCompatibleMod": true (#1784, #1789)

## v0.24.5

- Squads and sight: a player squad shares sightings as the original's GroupSense, aged by its living members; NPC squads no longer share foes; gunners on towers see the ground below (#1771)
- Combat and orders: a quick right click with only animals selected attacks a standing hostile; a squad leader joins its guards' fight, not a far chaser's victim (#1744, #1772)
- Campaigns and caravans: Talk to a campaign member opens as with any NPC; a player town's unfinished gate gives the announcement point outside it; trader caravans head home after a delivered announcement (#1735)
- Saves: a squad marked to be remade loads with its saved characters; regeneration waits only behind the loading screen (#1744)
- Craft and research: the Craft tab lists a weapon type's best unlocked model and the craft-list-fixed ones, best first; ITEMS and research blueprints scroll when they overflow (#1773)
- Trade: a trade opens with the talker's window and stays with them until the player selects again; a held trade customer yields the inventory window to a looter (#1760)
- Building: ghosts stand on finished furniture under the cursor (refused past a 5 deg lean); farms without collision keep ghosts off their plants; dismantle refunds lie on the ground on slopes; sites over a hole in their floor keep it; builders reach sites hung on a wall indoors (#1732, #1739, #1742, #1761)
- Jobs and AI: relaxers stand at outdoor tables instead of re-sitting every few seconds; a full inventory no longer freezes Getting food; freed slaves no longer climb back into a slaver shop's cage (#1758, #1759, #1767)
- Navigation and picking: road routes walk round the player's walls; End Poem's Hub tower can be entered; characters on a closed building's open roof can be selected (#1750, #1755, #1763)
- Characters: a character with two prosthetic legs gets no boots; worn meshes with no bone assignments are no longer drawn (#1741, #1749)
- Meitou settings: Dying shows for blood loss only while bleeding; hungry player animals eat severed limbs lying near them (#1756)
- Graphics: three Vulkan validation errors fixed (terrain resolve, lamp tiles, character gather) (#1740)
- Feedback: the thank-you message is translated (#1733)
- Code mods: tooltips on overlay and screen nodes, and a mod's own speech bubble (#1762)

## v0.24.4

- Raids and campaigns: announcements cut the camera to the speaker once per speaker and day; attacking gathering marchers starts the assault early; unarmed raiders draw their fists to ransack; stand-in leaders finish gathering and carriers put down revived mates (Fixes option) (#1682, #1689, #1692, #1702)
- Squads and combat: Protect allies helps mates fighting past 400; chasers reset cleanly on give-up; bar packages run only in home or friendly bar towns; travelling squads no longer slow for crippled mates (#1697, #1699, #1709)
- Caged prisoners and locks: caged NPCs destroy removed shackles and pick or cut their own cage locks; unarmed captors kill caged prisoners with their fists; container locks can only be picked or forced from their own floor (#1716, #1729)
- Lift, loot and first aid: reach counts from the target's radius for big animals and doubles once the walker stops so bodies in beds can be reached; mined rocks offer Loot on right-click (#1706, #1715, #1726)
- Hauling and storage: haulers and operators cap machine takes at what their target wants, skip non-storage machines and general chests, and jailers ditch stolen kit in town chests (#1708, #1713, #1731)
- Research: list hides entries with unmet blueprint-only prerequisites, updates bench stock while paused, and Reorder research freely (Fixes option) lets queued items drag past unqueued prerequisites (#1703, #1707, #1722)
- Towns, shops and saves: import gives unsaved towns their artifacts; shops restock at load with a player inside; player starts roll spawn bounties; dialogue cooldowns save and reset on import; Sleepers stay in bed (Fixes option) (#1670, #1695, #1719, #1720, #1728)
- Navmesh: interiors cut by a zone border join across the line (Ancient Lab); walkers in a closed door's polygon path out through its others, while attacks through a closed door face are blocked (#1691, #1720)
- UI and items: armour tooltips show Faction Uniform and stolen marks persist in storages across saves; steal and fence rolls redraw on retry while paused; duplicate notices no longer pile up (#1714, #1717)
- Graphics and VRAM: low video memory warning with an Interface toggle; character textures coarsen farthest first; sun shadows combine traced near with cascades far; dusk/powered character lighting, construction outlines, night water reflections, and missing mod mesh crash fixed (#1698, #1704, #1710, #1712, #1723)
- Ragdolls: world-pinned joints hold their start anchor so downed skimmers' tails no longer sink, and scaled animals' bodies turn with their bones (#1705)
- Code mods: inventory access and map marker filter hooks, town changes can keep residents, player-faction placed towns join campaigns and support traders and bed rent in any town, and custom job names use the owning mod's translations (#1687, #1694, #1700, #1711, #1721, #1730)

## v0.24.3

- Builders keep what they fetch while the site needs work (Fixes option, on). A builder with no room ditches to a storage within 1200 when Ditch items is on, or drops the plan and takes its next job (#1675)
- Unarmed raiders bash locked gates with their fists, and NPC melee waits for the bash instead of idling (#1686)
- Turret harpoons alert their target and count the gunner as an attacker; protectors go after shooters within gun range (#1689)
- Bodyguards guard their own goal's target, with no slave-owner or leader fallback; hired ones guard their contract's target (#1681)
- Slaves: saving right after a load no longer loses slave-list entries; guards treat an unshackled own slave as an enemy again, so ordered assaults land (#1660, #1661)
- Medics ask a walking patient to stand still from afar instead of following it (#1667)
- Remove Intruder: a gate shut on the way out no longer makes the carrier drop and lift the body again (#1690)
- Fast walkers no longer run off the side of a stair or under it (#1671)
- Navmesh: the floor past a closed door no longer joins the street; Mongrel's Shinobi Thieves Watchtower can be left again (#1685)
- World campfires burn whatever their power state, as in the original (#1688)
- Research repetitions show as the original's copies: Steel Bars 2 has only its own unlocks and needs the previous level (#1680)
- Esc menu captions use the game's translations; message boxes widen to fit translated buttons (#1684)
- Frame generation turns off for the run once VRAM reaches the guard's budget, which fixes device lost on 2 GB cards (#1683)
- Puddles no longer reflect sky the fog hides, such as sunset clouds in the swamp (#1666)
- macOS: the terrain no longer drops pixels (#1665)
- Code mods: shaders for character surfaces (a GLSL file named in meitou.json), a late data pass after every mod's data phase, and the goal line names a mod's job instead of Aimless (#1672)

## v0.24.2

- Picks a real GPU over a software renderer, lists every device in log.txt; Graphics card setting and `--gpu` (#1634)
- Look presets on Faithful too; mods ship look presets, and the look row lists the enabled mods' presets
- Stress-base benchmark: camera and simulation segments on a 163-character base
- Code mods: move NPCs to another faction (Defect, DefectSquad), take over a town building (#1613, #1644)
- Crafting benches keep leftover ingredients on a recipe switch for operators to carry off; critical weapon crafts give the next model up (#1631, #1553)
- Operators take output for a higher job at once and check inventory room first, so full inventories no longer loop (#1624, #1652)
- Builders fetch all a site still owes of a material (Fixes option); engineers repair every damaged door, and doors save their progress (#1545)
- Medics keep up with carried patients and turn back from treated ones; Heal Carried AI option (#1562, #1572, #1645)
- Caged prisoners: loaded ones no longer fight and vanish; picking, Use Tools and Use Strength reach neighbouring cages (#1594, #1605, #1618)
- Turrets: watchtower roof nodes, 270-degree turn off walls, gunners at the use node, bolts no longer stuck in the mount (#1592, #1595, #1598, #1604)
- Navmesh: Drowned Ruins shop and walkway, open ruins (Outposts s-I..s-V, Broken Watchtower), wall crests, Gunge trees, open bases (#1582, #1633, #1651, #1657)
- Movement: walkers no longer cut through thin walls, onto parapets or zigzag short of ramps; dogs no longer shove their owners (#1570, #1585, #1587, #1602)
- Raids: platoons wait outside closed gates, ransackers move on after a bash, raids aim outside outpost gates (#1570, #1589, #1642)
- Building placement: Slopeless placements work; town block tests the nearest town; tilted rocks no longer mined from afar (#1550, #1643)
- An attacked talker breaks off its conversation; corpse jobs skip bodies behind closed gates (#1638, #1640)
- Saves: carried residents, chosen race and gender, mod factions and bar beds keep; Reset squad positions uses the saved camera (#1567, #1603, #1623, #1625)
- Nav cache no longer freezes zones when squads are far apart; interior furniture effects (Hive hut campfire) (#1639, #1646)
- Night rain as bright as the game's; terrain material cache shades correctly mid-bake; a mod's looping music no longer stacks (#1586, #1591, #1614)
- The previous run's native crash is logged at start (#1619)
- Town farms on barren ground grow (Flotsam Village) and their farmers no longer stall; sparring no longer wears down nearby doors (#1649, #1650)
- Console: relation reads or sets two factions' relation (#1608)
- UI: selecting a building no longer opens a second storage window; building window clear of the extended info panel (#1544, #1590)
- Base-game records a mod changes read "Base game, changed by"; editor limits XML found by bare name, MyGUI attributes need no spaces (#1552, #1583)
- AI: raid leaders leave slope dead ends; town gate points and Remove Intruder carriers fixed; fight speed capped as the original (#1554, #1559, #1563, #1584)
- Woken dogs take orders sooner; bodies work out of overlaps after a fight; travelled platoons appear at ground level (#1601)
- Campaign columns no longer wait on a platoon with every member down; carrying a body while swimming works (#1617)
- Ray-traced sun no longer aliased by later passes (#1615); wall tops joining over a sloped parapet is an optional fix
- The title tornado easter egg is rarer: one landed blow in 10,000

## v0.24.1

- Code mods: full-screen post passes, lighting hooks with their own textures, look presets with mod settings, and mod settings on the Graphics tabs
- Letterbox setting; graphics presets reworked; launcher look row lists the enabled mods' presets
- VRAM rework stutters fixed; terrain shadow map no longer stalls the render thread on rebuilds
- macOS: Metal terrain, haze, water and character depth fixes and speedups
- Lua mods call loaded functions instead of recompiling each frame; the Lua HUD no longer closes on Escape
- Build menu search bar (Meitou interface); rain collectors refused on building floors
- Builders name missing materials; turrets and crossbows leave targets hidden in other buildings alone (#1548, #1557)
- Repair offered on any damaged or broken door; an own locked door shows Unlock alone (#1571)
- Freed slaves stay free and no longer walk back into cages (#1575)
- Ragdolls resting on nothing no longer freeze in mid-air; loaded characters no longer start in the bash swing pose (#1574)
- Parallel thinks no longer crash reading shared beds (#1568)
- The lost-limb line is said at the cut, however the limb comes off; worn fist weapons show their material's icon at every grade
- Meitou's paper text stays readable under UI mods that darken it

## v0.24.0

- Much lower VRAM use: texture quality split by kind, compressed formats and buffers, aliased render targets, leaner ray tracing and streaming
- VRAM guard keeps characters' textures, foliage within 3000 and draw distances on small cards instead of dropping them (#1424, #1429, #1439, #1440)
- macOS: Metal global illumination, ray-traced shadows, characters and grass, GTAO, water foam and reflections, tuned presets, an app bundle
- SMAA uses the reference lookup tables; anti-aliasing and render scale rows follow the chosen upscaler; grass takes upscaler LOD bias (#1526)
- FSR 3 frame generation works on RADV, and Linux FSR no longer smears still scenes on AMD (#1423, #1425)
- Optional 2D skybox cloud layers
- KenshiLua compatibility runtime for Lua mods, with HUD overlays, camera/combat events, coroutines and live script hot-reload (#1537)
- Extra Extensions: dialogue variable conditions, set/add effects and world state lists, DCs 1000-1006 (Quests & Contracts, Better Banking) (#1442)
- Combat stats, dodge and XP read as the original's; a blow that beats a whole squad triggers arrests as the original
- Arrests and bounty spotting use the full enemy test, and downed bounty holders are spotted
- A member stands in for a knocked-out or carried squad leader, and followers follow it (#1441, #1453)
- Chasers lead fleeing targets and keep melee targets during chases; packs spread out (#1419, #1507, #1509)
- Slave traders honour restraints; caged NPC captives leave their squads; shackle fixes and pick chances shown (#1459, #1503, #1504, #1511)
- Guards no longer juggle corpses, and intruder carry-outs resume after a fight (#1426, #1480)
- Shops lock up before bed and keep open doors passable; refused trades say so (#1506, #1512, #1521)
- Navmesh fixes: ruins, watershed slopes, uncovered tiles and Admag's longhouse stair are meshed; zone 14.35 no longer hangs loads (#1430, #1474, #1495)
- Move orders to ground off the navmesh walk there instead of being dropped; jobs and tasks respect the character's run speed (#1421, #1541)
- Buildings: basements, tall buildings and multi-shape interiors clip floors cleanly; shared beds take several sleepers; turrets stand on wall walkways (#1444, #1498, #1500, #1536)
- Building: wall lines and snaps follow the original, wall ramps get built, sloping-floor placement works, outposts extend past their radius (#1432, #1447, #1522, #1523)
- Builders, operators and machine outputs take materials and goods sensibly (#1481, #1484, #1487)
- Blows no longer damage gate buildings or open gate leaves (#1496)
- Medic button treats patient after patient (#1469)
- Talk: lines with no replies end the conversation as a bubble; squad searches use what the speaker sensed (#1428)
- Craft tab lists only your and your allies' stations; Offer Inventory on every own machine with one (#1445)
- Items dragged out of a loot window can drop on the ground (Advanced setting); ground bags offer Pick Up, Steal and Loot (#1470, #1489)
- Inventory pauses its character while open; tooltips name the mods a record comes from
- UI: squad frames reorder by drag again; numpad keybinds work; CJK mod text shows; F10 Items lists research blueprints (#1435, #1443, #1455, #1515, #1516, #1520, #1539)
- Container and cage panels show lock state and complexity (#1502)
- Body skeletons follow their animation links, so mod finger skeletons and carried bodies animate; off-screen animation keeps 5x pace; legacy body files load (#1418, #1436, #1535)
- Worn items keep mesh LODs twice as far as the body; optional load-time armour clipping fixes on the Fixes page (#1524, #1531)
- Audio output reopens when the system default device changes (#1525)
- Beds in tilted buildings tilt their sleepers; animals sleep on the ground; worn fist weapons can hide hands (#1420, #1438, #1450)
- Imported saves keep faction rank and relations; the launcher reads edited saves' mod lists (#1433, #1490)
- Mod API: per-mod character tags, mod item icons, shown text per character, screen click positions; removed API now fails the build (#1478, #1508)
- Benchmarks page: one version range at a time; this release starts a new range for the VRAM changes

## v0.23.2

- Town NPCs no longer cut a stair's foot across the ground beside it or into the storey below their goal (#1414)
- Guards and other walkers no longer circle endlessly at a corner or a stair ramp; navmeshes rebuild once (#1387)
- Slave gatherers reach a cage from its own floor and give up on cages they can't reach, ending the slave-taking loop (#1383)
- An NPC medic finishing a friendly prisoner's first aid takes it out of its cage, as the original (#1414)
- A mod's run animation in another file no longer changes the run speed of characters, and action ends keep their timing (#1410)
- Zoomed in near a building, the ground no longer vanishes (#1411)
- The launcher's Benchmark page offers every benchmark, so Shark fly-by needs no Bases run first (#1412)
- Benchmark runs show the fps counter from the start
- Storages get put and take priorities, set in the panel or lowered with a right-click
- Buildings you built can be named
- Haulers fill armour and weapon storages with loose gear of their type
- The Craft tab's item description shows the crafted product's stats
- Worn unarmed weapons sit on the body's skeleton
- Mod API: mods add bars to the building panel, and job offers may take any faction's buildings (ModJobOffer.Owners)

## v0.23.1

- Right-click and drag item moves between two of your characters' windows respect trading range (#1378)
- Beds and other furniture on the roofs of closed buildings can be clicked again (#1376)
- Characters inside a building you view from outside are drawn again, so slave shop slaves show without walking in (#1392)
- Items on furniture on an upper deck no longer show through the floor above (#1395)
- Town mines, wells and farms no longer mark their goods as stolen, so shops stop asking to fence them (#1379)
- Skeleton beds show their rent, and a free bed of another faction shows "(Pay c.0)" (#1381)
- Escaped slaves and ex-slaves show Situation, Looks like a slave and Time remaining in their status tooltip (#1398)
- A caged character opens the cage's menu with the prisoner's beside it, so cage and shackle options no longer double up (#1385)
- A cage shows the original's pointer: escape when unlocked, lockpick when locked (#1392)
- Cages are entered, freed and picked only from their own floor, by you and by NPCs (#1396, #1397)
- Locked doors at the top of a ramp are picked from the door, not from the ground below (#1405)
- Bought slaves leave the pen and head for a town instead of idling, and keep their orders through save and load (#1386)
- Slave carriers give up when their slave gets back up; one gatherer per cage, and caged players are processed by guards who see them (#1382, #1383, #1392)
- Sleeping guards get up only for strangers they hear, so bedded slaver guards stop getting in and out of bed (#1403)
- Sleepers take the first free home bed no squad mate claimed, as the original (#1387)
- Town patrols throw intruders out through the Hub's gates instead of juggling them in its centre (#1399)
- Miners walk to the edge of large rocks instead of standing idle (#1391)
- Operators haul full output to the nearest machine that takes it (a stone processor), not only to storage (#1406)
- Melee training dummies are trained with the character's weapon drawn (#1401)
- Punches cut the fist on chain, plate and prosthetics; flesh only stuns, as the original (#1380)
- Beak Things and other fast chasers catch runners on slopes (#1394)
- A body saved while still falling no longer freezes in mid-air on load (#1388)
- Characters high above the terrain (bridges, walkways, upper floors) no longer randomly move at double speed (#1384)
- Blister Hill's Weapon Shop can be walked into and out of again; cached navmeshes rebuild once (#1393)
- Textures: draw ranges come back after a VRAM squeeze, and optional growth no longer clamps them for good (#1390)
- Full screen goes to the window's monitor, with a new Display > Monitor choice (#1402)
- Medics use only kits from their own inventory and stop when theirs runs out, as the original (#1407)
- Ceiling lamps and fans hung inside a house are drawn on the floor they belong to (#1408)
- Debug give item puts items in an animal's backpack, never its shut inventory (#1375)
- A graphics driver that refuses Vulkan 1.3 is named as such in log.txt and the launcher's Detect, not "GPU not found" (#1409)
- Code mods built for another game version show the needs-an-update notice instead of Harmony's error

## v0.23.0

- Unified AI chooser & real order queues for all NPCs, squads, raids, and town/captive duties
- NPCs rescue downed allies to beds (148/106) and bandage their own crippled legs (269)
- Off-screen town overrides (with mod API) and KEP town name override support
- Outpost life: shoppers buy from counters, wandering traders visit, autonomous squads guard
- Campaign platoons run full minds, ransack outpost houses, and follow proper retreat rules
- Overhauled Auto-Haul (152/124): room/stacking checks, loose-item pickups, and fuel generators
- Engineer job repairs broken/damaged doors of complete buildings and owned town houses
- Building: wall upgrades with attached pieces, turret/light snap nodes, and outpost build ring
- Building: placement ghosts show usage nodes, build mode opens player interiors, 3D floor tests
- Doors & locks: swing animations, material durability, condition/lock bars, shackle picking
- Adaptive exposure (Meitou, 1-3x slider) and lit footstep dust/spray at night
- Cross-fading regional weather, room GI & lamp lighting fixes, 32k traced scene instances
- Low-end & Metal: simple terrain shading, lean shaders, GI off on --low-end, Metal DoF/filters
- Clothes keep blood stains after healing (Advanced) and wash clean
- Audio: Mute/Quiet corpse flies settings, turret GUN_DATA sounds, build-only loop audio
- Characters: weapon/model scaling, live animal anim scaling, 8+ part/tail limb saves & scroll
- Settings: per-skill Squad XP with HUD display, Max faction/squad size & Max squads sliders
- New Fixes toggles: raid progress, guard body passing, turret Assault, buried ruins, caged idles
- Inventory: stack split (Shift/Alt/Shift+Alt), dropped stack merge, right-click equip bags
- Queues & panels: scrollable/reorderable queues with progress & X, full town machine/farm info
- HUD & UI: movable/translucent Settings with mod search/filters, autoscrolling dialogue log
- HUD & UI: carried squad name tags, hull-height tags, greyed-out menu rows, fallback mod fonts
- Full localisations for all nine Kenshi languages and build-time translation checks
- Saves: Wine prefix discovery (Heroic, Lutris, Bottles), navmesh-first loads, atomic configs
- Performance: pooled texture buffers (lower RAM), faster WorkerPool, staggered ticks, 5x cache
- Code mods (API v3): NuGet refs, cross-version binding, IModData pre-build data phase
- Code mods (API v3): chooser/AI, observers, world states, UI/shown-text, FX, glow & audio hooks
- Data mods & RE_Kenshi: crossbow ammo lists, custom weapon attacks/skills, 36 more ports
- Launcher (v1.16-v1.21): redesigned Mods page, Linux AppImage install, built-in benchmarks
- 169+ bugs fixed since v0.22.1 across AI, combat, crime, slavery, jobs, navmesh, UI, and saves

## v0.22.1

- RE_Kenshi ports are no longer shipped with the game: they are workshop mods kept up by their maintainers, and the launcher offers the ones Meitou endorses. Proving Grounds players: subscribe to [Meitou] Proving Grounds by roscatoday (launcher v1.15.0 does it in one click)
- Photo mode: pose, light and look tabs, a transform gizmo, colour filters, vignette and film grain, cropped and larger pictures, hidden weapons; also on Metal (no depth of field yet)
- Footstep dust on dry ground
- Worn plate is as metallic as its painted gloss says; a Polished armour switch brings back the shiny look
- Town patrollers no longer pick or bash a shut building's door on their round, so guards stop fighting them as burglars (#974)
- A mod building whose part mesh is outside the install's data gets its clickable hull, so mod farms can be clicked
- Cut-outs in heavy fog are no longer drawn in 2 and 4 pixel steps
- Metal: the console, tools and screenshots work
- Feedback issues with a load order too long to link list the mods that fit and a page with every workshop link

## v0.22.0

- Graphics: lighting checked against a path-traced reference; traced lamps and character light at a fraction of the cost, faster loads, quality tiers and measured impact labels; more Metal improvements
- Near tree fade (Meitou, on): large trees between the camera and its pivot dither out, keeping 20 % of the tree
- Official ports of RE_Kenshi plugins: an enabled ported mod runs Meitou's port in its place; Proving Grounds is the first
- Fixes: Swamp turtle attacks (on): animals with a drawn weapon butt and bite, and swamp turtles fight back (#942); Swamp Turtle FIX counts as built in
- Fixes: Rain in open buildings (on): rain, dust and ash are cut inside buildings and in front of one with its roof hidden (#945)
- Fixes: holes and needles in the ground are filled and lowered; prisoners hold still in the pole or cage pose (#917)
- Characters: the original's head turning toward what a task looks at, a Fixes option to turn the head back, optional gear sway for hanging weapons and backpacks
- Build mode keys (rotate, height, tilt, undo, apply) are rebindable in controls.cfg (#970)
- Slavery: enslaved player characters obey again (#961); freed prisoners flee or follow instead of caging themselves, and re-chained slaves obey (#957); slaver caravans deliver as a squad (#904); roaming squads' captives follow their slaver; Garret's slave follows its master (#938)
- Cannibal raiders take a captive to their home town (#890); raids survive a reload of an imported save (#952)
- A friend's crime no longer starts runaway wars with allies (#948); a knocked-out culprit's crime runs out (#900)
- Town patrollers stop at locked gates: Mourn's guards no longer open the lab gate (#885); guards reach the Reaver on its cliff (#923)
- Barmen and guards turn to watch who they sense, so a barman greets a player behind him (#930); characters in a hidden interior say no event lines (#930)
- Benches: Output full once a finished item can't stack, unused sections show '-' and take no items (#951); Repeat Queue works (#950)
- Operators fetch inputs, haul and output from the original's range (#963, #965), take their tool on arrival (#969); a switched-off machine draws no power (#962)
- Town workers and slaves hold their mine's or farm's tool (#920); far NPC farms grow as if watered (#918)
- A medic playing dead treats itself (#870); a character carrying someone keeps working machines (#915)
- Animals of a bar squad no longer sit on stools (#968)
- Town buildings nobody moves into stand empty, as Black Scratch's Y-House (#922)
- Inventory: a turned Large Backpack goes on the bag slot (#877); a back weapon in the lower back row shows when drawn (#967); limb slots refuse a wrong-side prosthetic (#954)
- Item pick-ups reach items on furniture only from their own floor (#901)
- Blood splashes on raised or sloped floors are no longer cut off (#972)
- Fixed broken save loading and two simulation crashes; a failing code mod no longer blocks new games (#937)
- Title menu stays clickable (#924); Import's advanced options show in the Meitou UI (#960); AnimeRace Face+ subraces get their sliders (#966)
- Camera: leaving the free camera resets the lens to 50 degrees; cinema Space plays only in the free camera
- Name tags clear taller characters' heads; brighter character editor lighting
- Action and dialogue logs are written off the tick and off by default
- Fixed background fps on macOS
- Code mods: floating task bar over a character

## v0.21.0

- AI plans run step by step as in the original: a running step ends by its own finished test and conditions, walks re-plan when they end, and orders and jobs leave by the original's rules (a move order ends within 12, a failed walk drops only that order)
- NPCs keep a running plan instead of re-choosing it each think; gate guards keep manning their gates (#816)
- Sight: NPCs look at one sensed character per update in turn with a 1 s line cooldown, so a guard's insult no longer silences the captain (#807); player characters see all round, so Heal All treats the downed behind a medic (#843)
- Crime reactions (escaped prisoners, slaves, trespass, intruders) come from what NPCs see and cut into conversations, as the original
- Locked doors: NPCs unlock their own, bash out, or pick and cut their way into another faction's building; player characters do the same on an order, else "I can't get there."; picking or cutting puts a weapon away first, bashing draws one (#803)
- Town patrols no longer stroll into private buildings such as Sho-Battai's noble house (#803); animals only enter buildings that allow animals and that they fit
- Noble hunters no longer start a hunt inside a town (#807)
- Thefts out of buildings book against the building's resident owner; wells, farms and empty houses book nothing (#808)
- Obedient slaves gain the workplace's XP; town, outpost and home workers gain XP at benches and dummies (#812); guards catch a slave walking off or sneaking (#813)
- Doors walkers open stay open, as the original; the "Doors close behind" setting is gone (#816)
- Rebirth's slaves no longer escape after a load: saves name each slave's owner
- Bodies of NPCs you killed survive a save (#860); wiped town and nest squads regenerate as in the original
- Hired mercenaries follow their employer off screen and fall back to the outpost they were hired near (#858); base defence contracts guard your outpost (#856)
- Import keeps the items in your buildings (#811)
- Shops: stock is drawn and placed as in the original (one of each map or blueprint, money as real cat stacks, unusable cabinets left alone) (#805); a shop you stood in restocks only after its town reloads (#833); you can put items into a shop's stock containers (#851)
- An open trade stays open at any distance; trading beyond range is refused (#844); townspeople buy from shop counters you built in their town
- Inventory windows: loot, containers, storages and trade open in one row and close together; Esc closes them all, overview and stats included (#834)
- Containers show an item's real grade and stats, and their real lock after a restock
- Backpacks and other gear are equipped by slot as in the original, so bought bags and thieves' backpacks can be worn (#819, #821)
- A medic with both arms out no longer kneels forever (#837); first aid with only a robot repair kit repairs robotic parts (#884)
- Sneaking: the Run speed readout and Group speed follow the sneaking cap, and every speed change (injuries, hunger, gear, water) reaches the mover as in the original (#841, #882)
- Stealth KO and Kidnap chances show on the character under the pointer while paused (#878)
- Follow orders end when the followed character is attacked or goes down; Hold keeps its point beside the leader (#838)
- Operate and turret orders end quietly when the machine loses power
- Fast characters at 5x no longer outrun the navmesh (#824); new "Pause while loading" setting (Advanced, off) holds the game while zones round the camera load, as the original
- Shark's Swamp Store can be entered (#854); Admag's walls no longer form an island patrols stand on (#798); characters on a too-steep slope walk off it (#894)
- Buying a ruin removes the squatters' camp pieces and debris round it (#857)
- Ruins lose all their fixtures and items; a ruin stood up by a town takeover is furnished anew; town takeovers rebuild homes in every zone
- Town battery banks hold charge and refineries in homes work
- Saves no longer grow on every resave of an original save; ruins the player repaired in the original load standing
- The character editor's animal no longer freezes (#825)
- Mining works on mod rocks that have a collision mesh (#852)
- Puddles reflect the sky and clouds, not the treeline (#820)
- Bounty-hunting guards and alarm investigators only chase criminals they can see (#897); a guard who can't carry leaves a downed bounty to one who can (#906)
- NPCs no longer lift a player character who is standing (#892, #893); a town without a jailer keeps a character in a cage only with a sentence (#889)
- Death messages say how a character died (#909); the stats window's description follows the row under the pointer (#910)
- Farmers move on from a watered growing farm (#913, #914); roaming squads stay while a member lies knocked out (#912); birds land beside their target (#880)
- Squads tab: big squads' portraits wrap into rows (#822); a start's extra squad templates make their own squads (#826)
- Bags on the ground keep their contents through a save (#862), and a bag holding items can't go inside another (#863)
- Builders hand over every owed material before building (#855)
- Raids not made yet keep their men through a save (#861)
- Corpse disposal: NPCs and the player's job use town pits, furnaces and shredders as the original
- A town whose prisoners outnumber its cages loads without crashing; Flotsam Village no longer crashes
- Mods: Workshop collision files are found by bare name; a mod's map files and features replace the game's; RE_Kenshi file rebinds and sound banks work
- Squad XP and Others' XP settings (Advanced) take in the Player-Only XP mods
- Bloody footprints follow real footfalls with each body's own sole
- GI 64 probe rays option under Indirect light; small cards (under 4 GB) keep more VRAM for ranges
- Debug menu: item browser, character editor and quality filter; logs of actions and dialogue can be attached to feedback
- Code mods: many new hooks (player squads, outposts, purses, trade prices, map markers, combat hits, wear rules, right-click rows, squad AI options and more)

## v0.20.1

- Sight: NPCs, witnesses and guards no longer see player characters or sneakers through floors and walls; building collision blocks sight and line of fire (#781)
- Fights in water: no melee on a target in deep water, a running fight ends when its target swims, an attack order waits until the target is out, and a threatened swimmer runs (#778)
- Fights: chasers no longer take a target's engaged slots (#776); town guards man turrets while they sense an enemy, as the original
- Walkers stuck in mesh holes at zone lines or under raised floors walk out, and root motion no longer carries bodies into them (#774, #780)
- Walkers slow into their stop as in the original (#742); standing characters breathe (#742)
- Nest squads patrol round their nest instead of scattering kilometres from camp (#771); town squatters stay at their homes
- The Hub's squatters no longer block the Bar thugs and Pacifier
- Shop stock is spread over all a trader's containers (#768); the Lost Armoury's vendor stock is no longer wiped (#758)
- Automatic town machines (Well II/III) run on their own and can be looted (#763)
- Crafted items are hauled from full benches to storage, and food runs use storages in a bought house (#762)
- Bags in the inventory: confiscation, smuggling searches, looters and starving looters' food runs reach bags carried in the inventory
- Putting a worn weapon or armour into storage takes it off the character (#761); downed and carried characters put their weapon away (#760)
- Ragdolls: carried and limb ragdolls keep their root; races without a Bip01 skeleton ragdoll correctly
- Stealth KO is offered on another faction's prisoners, Rebirth's pole slaves included (#757); slave watchers no longer catch a sneaking slave they never sensed (#759)
- Guards no longer throw knocked-out patients out of town from a bed (#751)
- A stolen item's tooltip names the person it was stolen from; a wanted diplomat's bounty tooltip lists no bounty rows, as the original
- Conversation choices wrap and the player panel grows upward to fit them (#775)
- Edit boxes: a double click selects a word
- The load window's Hide Kenshi saves tick is remembered between restarts
- Camera leash (Advanced, on by default): the camera and free camera stay within 2250 of your characters, as in the game
- Movement marker hides along with the interface (F7)
- Traced sun shadows: a new "traced near, cascades far" choice, on in the Ultra and Extreme presets
- Graphics settings: an unchanged Faithful look no longer shows the "As the game ships" label
- VRAM on small cards: more memory held in reserve and safer memory growth, against out-of-memory failures (#745)
- Less Buggy Bughouse's collision boxes no longer bury the Bughouse floor (#766)
- Debug menu: categories, mouse support, more cheats, a recruit action and a Faction relations view; drawn on top on Metal
- Code mods: mod settings get subgroups and visibility conditions

## v0.20.0

- See-through items: a clothing or armour material's opacity map makes it see-through, blended cleanly over the scene with no dithering or ghosts under DLSS (#562)
- Glass bottles (Meitou, on): sake and rum bottles are real glass, refracting the scene behind them with reflections, highlights and the drink inside; Faithful draws them solid (#562)
- Lamp warmth (Advanced page, Meitou default): yellow-green ceiling lamps, spotlights and searchlights are drawn amber
- Fight crowds as in the original: fighters no longer pile onto one target, waiting fighters hold their ring, and fighters either side of a doorway swing at each other (#632, #705)
- A player character leaves a fight once nothing threatens it or an ally (#695); a noticed incoming swing clears the repeat penalty, as in the original
- Stealth: a sneaker behind a wall, floor or terrain is not spotted (#588, #655); escaped slaves and prisoners are caught only once a guard's spot meter fills (#649)
- Stealth KO on an upstairs caged slave works, and a KO walk that can't reach its target ends (#649)
- Prisoners on a pole pick, cut or break their lock as caged ones do (#642); cutting a lock shows the Cutting bar (#656); caged prisoners can be talked to, so Recruitable Prisoners works (#737)
- Guards: a stray bolt no longer books its victim for Assault; Hub citizens crying out at skeletons run instead of brawling (#648); guards open their own gates to reach a target (#595) but not to reach an animal (#645)
- Bandits no longer treat a character at a town's edge as an enemy (#599); slaver raids no longer turn the squad on its slaves (#694)
- Arrests from dialogue give up outside the guard's town (#666); a guard whose arrest ends mid-strip stops kneeling (#698)
- Hired bodyguards follow their employer (#658); the map shows campaign squads and hired squads (#664)
- Sleepers stay in their bed after a load (#684), face along the bed (#718), lean with a sloped bed (#688), and a body laid in a bed lies on the mattress (#733)
- A sleeping shopkeeper no longer serves, and a caged or tied trader offers no Trade (#582, #641)
- Wild squads spawn on the ground, each member at its own spot, not on a ruin's upper floor (#731); nests don't spawn next to the player (#731)
- Navmesh: no detours round dips or stairs (#392, #408), no thin holes (#415), no swimming to one bank and back (#607); the Waystation bar can be entered (#436)
- Characters with a leg down swim in deep water (#651); Group speed holds after a load (#729); Walk/Jog/Run applies to a walk under way (#691)
- Move clicks on walls and foundations stop at the wall's foot; the camera pivot keeps big decks' floors
- Floor picks reach a tower's ground floor below a hillside (#712)
- Inventory windows open at the original's margins and sizes beside their partners; farm crop stats and condition bars are back
- Animals: food given to a bagless animal says "No room", and a worn bag takes it; bagless animals eat what they fetch; a worn bag can no longer be put inside itself and lost (#703)
- Shops: new traders no longer start with 2,000 cats (#659); caravans sell their pack animals' loads (#657); shelf respawns survive a save (#631)
- Stocked homes spread loot over their containers as the original (#685); camp loot lies round the residents' homes
- Item tooltips in other factions' containers show the stealing chance (#702)
- Captives split off wild squads survive a load (#677); unique recruits no longer duplicate (#701); The Hub's bar stays standing (#673)
- NPC medics treat by their own senses (#643); a kidnap victim caged in another faction's cage is freed once served (#628)
- Town furniture panels show Workers, Efficiency, Max Skill Level, Training and Power lines as the original (#697)
- Machine, seat and bed animations play at the original's rates (#634)
- Build mode: right click picks a queued ghost back up (#663); list highlights follow the category (#670); Craft list scrolls (#672); research bench ARRANGE button (#639)
- Plastic surgeons grow back a shaven head (#726); Eyegore draws the South Hive head (#692)
- Mining works within reach of a rock's footprint (#587); taking water from a town well is not theft (#638)
- Dialogue chains stop when the conversation closes (#707); "Not enough room" only for the player's characters (#683); "It's locked." once
- Water reflections no longer mirror stand-ins of standing buildings (#668)
- Skin mods' #rrggbb text colours are read, so dark UI mods aren't black-on-black (#660)
- Vulkan: no dark triangles on carpets (#661) or dark pixels along edges on RX 580
- Frame generation: no more 'Failed to create cursor' crashes in long sessions (#652); with vsync off it is no longer held at the refresh rate
- Enhanced hardware mouse: the action icon no longer trails
- Debug menu: character editor and drop-item picker
- Code mods: AddSkill, AddMedicalMeter, stat modifiers, custom weather kinds, bone anchors and bone meshes (#602, #740)
- Launcher: Ctrl/Shift multi-select and group moves, Steam workshop link icon, a warning on mods that blank the mods above them (#650), macOS workshop sync
- --cache-root moves derived-data caches elsewhere (#601)
- Metal: more rendering fixes and the hover outline

## v0.19.0

- Graphics options sorted into tabs by subject, one master switch per effect with its technique under it; quality tiers up to Extreme set the Meitou effects, chosen by GPU class on first run
- Settings: a search box (Ctrl+F) over all pages, Collapse all / Expand all, cut, copy and paste in number boxes; the frame limit moves in 1 fps steps
- Traced sun shadows on ray tracing GPUs, grass included; traced lamp shadows for every lamp, which characters cast and receive
- Hybrid global illumination (a world-space light cache over the probes), GTAO ambient occlusion, reflections on glossy surfaces, contact shadows
- HDR output, with white and peak brightness, in the launcher and the in-game menu
- Photo mode: free camera with lens, roll, exposure, depth of field, time of day, slow motion, grids, frames, named presets and a Gallery button
- Free camera looks around with the mouse alone; depth of field for the free and cinematic cameras
- Advanced materials: hair highlights, cloth sheen, skin, eyes and metal on characters, each with its own switch
- Wet world (optional): puddles in the rain that splash underfoot, drops on characters and objects; characters are wet from the weather and from wading
- Optional blood on weapons, armour and clothing, kept over a save; blood on surfaces no longer vanishes while in range
- Footprints and drag marks in soft ground, shaped by each foot, paw or hoof
- Water: shore waves with breakers and foam, wakes and splashes from characters, no light rim round swimmers
- Ground: sharper close up, a parallax depth slider, terrain normals lit as the game's
- Grass: far grass keeps its cover, no veil over moving grass, and costs about half the GPU time
- Portraits and the character editor get a fixed studio light; optional bar set for the editor
- Still characters, the camera and stuck bolts no longer shake far from the world origin; birds, bolts and doors no longer trail under DLSS
- DLSS: no device loss after switching it on and off repeatedly
- Loading no longer waits 20+ s on mesh remakes; late-game saves load faster
- Great Beak Things and other animals that were invisible are drawn; a race with no body mesh shows as a plain human, as the original's
- Dropped weapons stand blade down as in the original, and dropped items land where the character could stand
- Decapitation takes goggles and masks with the head; lamps glow only at their bulb; Shield Bridge decks keep their texture at distance
- Player outposts in saves follow the original's rules: the base panel shows, towns keep their centre and radius, NPC town machines get their town's power
- Homeless squads spawn by the original's spot and share rules
- Every guard who sees an assault reacts (#599); a fight ends when the only enemies left are caged (#629)
- A prisoner picks or breaks its own cage's lock (#628); a released prisoner no longer attacks its jailers (#599)
- Escaped Prisoner clears outside every town, and a disguise hides it (#605); a caged character's bounty shows once its timer runs out (#611)
- A carried bounty or kidnapped NPC stays carried and survives a save (#590, #622); slaves handed over or bought free stay gone (#619)
- Miners keep working after a reload (#598); worked rocks keep their ore and progress (#596); ceiling lamps get built (#592)
- Town farms grow, and town machines can be used and looted (#625); homeless NPCs no longer sleep in private houses (#618)
- Saved town squads load into their own town, and the Hook Waystation's Snailhouse bar stands (#630)
- Knocked-out bodies no longer fall through watchtower floors (#608); wind generators no longer go up through a roof (#603)
- Animals break off a meal to fight and play their eating clip (#623); a victim being eaten wakes up; animals never spot bounties
- A medic's ask to stand still holds an idle player character; a picked attack ends with its target
- Partly used medkits keep their charges when stacked (#620); a polearm given to a character goes into its weapon slot
- A carried body takes the click and a carried squad member can trade (#604); another faction's private house shows Private (#610)
- New optional settings: Loot into backpack, Hide hats, Follow camera offset, Item rotation in place
- A character's bag opens with their inventory (Open bags at once, a Faithful / Meitou switch)
- Damage numbers rise on game time; foliage and birds stand still in a pause
- Mods: UI Image nodes show a picture file or a character's portrait; SetSquadAutonomy and SetSquadHome put a player squad on AI packages; float settings; ground softness table
- Metal: clouds, water reflections and post effects are no longer upside down, no more fog artifacts, fewer render stalls (#635)
- Portraits refresh one a frame for sharper textures instead of all at once, so no stutter
- macOS: MetalFX can be switched off; Linux: saves made under Proton are found

## v0.18.0

- Town residents move into the same homes, shops and house layouts as in a vanilla new game; signs the original never shows are gone
- A building remembers the last squad made at it, as the original's: For sale shows its home, and saves keep it
- Pack animals show the bag they wear (Garru Backpack, Bull Backpack) (#581)
- Swamp House floors are no longer black (#583)
- Camera: the scroll wheel sets the free camera's speed, shown for 3 s; Shift pans faster (200%, Faithful / Meitou switch)
- Camera turning lags less above 60 fps; Controls gets a Camera smoothing toggle (#531)
- Pause after loading and Animals pick up items are Faithful / Meitou switches; Meitou pauses after a load and keeps animals from picking up
- Space resumes the game after the pause button
- Bloody footprints after walking through blood
- Turret gunners man the turret from within its use range, not from 15 m off (#580)
- Locked gates hold on tilted buildings and slanted doors, such as the Ancient Lab Ramp Gate (#560)
- Stealth KO on an unconscious target ends at once, with no swing or assassination XP, as the original's
- Fighters attack targets standing just off the navmesh edge (#559)
- Eaten limbs leave no severed limb item (#564)
- Saves: a character from a removed mod loads as an Exile, as the original's (#577)
- The Slaves start keeps its escaped slaves, and new player slaves get the Obedient Slave job; Rebirth's hunger and escapes match the original (#515)
- A town building's Open to public line reads the flag its residents set, so private homes no longer show Public
- Trading with your own squad member no longer closes the window (#511); a race word in a trader's line no longer switches the speaker (#567)
- Town furniture and camp buildings are selected with a left click, and selected furniture shows its town (#512)
- Fitted prosthetic limbs can be taken from loot windows (#554); dismissing a character onto the squad panel works again (#556)
- The sand at the Watchtower's foot no longer counts as indoors (#578); windmills no longer sink when placed (#557)
- The Settings window scales up to fill high-DPI screens (#573); the empty general storage heading is hidden (#561)
- Code mods can add equipment slots (#570)
- --headless plays no sound
- macOS: loading fixed, and blood decals land where the fight is, outdoors too (#586); separate .NET 10 packages for older Macs (Ventura) (#555)
- Metal: smoother frames (shaders compile in the background, the GPU starts before the display is free), and an Auto memory budget sized to the Mac (#584)
- Contributors panel redrawn

## v0.17.4

- Stolen items stay stolen when dropped and picked up, and through a save, even from empty houses or towns that have unloaded (#544)
- Town turrets can be manned with a right click (#545); town chests and cages are selected with a left click (#512)
- Unpowered machines refuse operators with "It needs electricity." instead of starting and stopping over and over (#546, #548)
- Sound no longer cuts out for good in big crowds (#538, #542)
- No more blows landing through bars or thin walls (#439)
- A character ordered into a bed they stand next to stays in it (#536)
- Camera: following a carried character no longer shakes (#534); it follows at the hips and stays above raised floors
- Walls on the camera's side hide when a floor is opened up; rugs no longer show their texture margins (#530)
- Mod armour and collars with a vest texture no longer paint the whole body (#533)
- The boulder at Tower of Abuse's ramp no longer blocks it (#406)
- Title screen no longer hangs at a short NPC View Range, and the title fight no longer loses that setting
- Runs on .NET 11; launcher v1.10.0

## v0.17.3

- Bandit camps, nests and homeless squads no longer spawn in water or inside town walls, as the original's spawn spot rules (#496)
- NPC squads whose leader died follow a living member instead of standing by the corpse (#529)
- Patrol leaders walk to the patrol point and move on, instead of milling round it (#528)
- Guards no longer restart an endless chase after an NPC trespasser (#519)
- Squads over 40 no longer stand idle beside their fight (#412)
- Fast walkers no longer stutter round corners (#429)
- Crossbows: reload progress on the State line (#525); unequipping one mid-fight no longer crashes (#526); turret Loaded bar drains during reloads
- Stats window shows whole skill levels, not rounded up at 50% (#514)
- Inventory: ARRANGE sorts only its own grid (#524); pinned windows keep their bag and OPEN BAG works on them (#523); no oversized backgrounds
- Rebuilt town ruins' doors open on screen (#522); characters walk out of a chest on an upper floor (#460)
- Shaved heads show; birds no longer sink into the ground (#409)
- Intel macOS: no longer crashes at launch (#461)
- Contributors panel redrawn

## v0.17.2

- Interface scale setting (50-200%) for fonts, skins, panels and windows; 4K radio buttons and save list columns scale up
- Main menu style is its own setting: Meitou or Faithful title, whatever the UI style
- Character draw distance slider (the game's NPC View Range) on Graphics > Characters (#413)
- Slavery: an unshackled caged slave is shackled before processing, then bandaged by its owners (#508, #509); the slave buy list offers only the slaver's own slaves (#425)
- Building: ramps snap to walls so turrets mount on them (#459, #431); furniture no longer cuts into walls (#399) or founds an outpost in a bought house
- Steal, pick-lock and loot follow the Highlight binding, not Alt (#453); controls.cfg bindings are read as defaults (#385)
- Storage in trading range from its position too (#505); general storage takes armour and weapons by hand again (#503, #493)
- Saves: buildings listed outside their zone no longer saved twice (#493); empty inventories stay empty; Staying close targets kept (#447)
- Sleep: a healed sleeper gets up (#500); a broken-legged sleeper lies in the bed (#391)
- Animals: death items, weight and capacity, stats, inventory rows and pack sleeping as the original (#471, #445)
- Medics: only reachable kits count (#437), carried characters treat no one (#417), skeletons need Robotics to repair themselves (#407), repair beds heal damage (#395)
- Dumb NPCs such as Agnu can be talked to again (#446); arrival banter only between squad members on screen (#430)
- Put in cage and lock picking walk to the cage's floor (#432); Set Free on a prisoner in another faction's open cage (#435)
- Craft and research queues show with older layouts such as Dark UI (#463); HLP opens the Tutorials (#443); windows may be dragged off screen (#444)
- Miners haul full output and reach their rock (#388); workmasters keep up with running slaves (#402); trestle bridges walkable underneath (#403)
- Camera no longer enters a ruin's base at close zoom (#483); long names widen their name tag; AMD device-loss fix (#319)

## v0.17.1

- Version tag fixed: the build reports v0.17.1, so the feedback button and code mods' game version ranges see the right release (#379)
- Faithful UI: scrollbars on the Jobs list and the squad portrait grid
- Tab bound to Inventory opens it while a campfire's window is open; the campfire's output line no longer takes typing (#383)
- The Hunger bar's tooltip shows the racial hunger rate and the other hunger rate factors, as in the original (#377)
- Shopkeepers open their doors at opening time, not only unlock them
- A guard on an open top floor bandages the prisoner caged beside it

## v0.17.0

- Code mods: mods can ship C# code (meitou.json) with dependencies, load order, a settings page and save data; mod-check in meitou-tools
- Mods' own leveldata loads, so towns and buildings a mod adds to the world appear
- AI decides as the original: player characters and NPCs pick goals and jobs through one chooser; NPCs join fights only by their combat goals
- Senses as the original: sight, hearing and squad sightings; every awake NPC spots sneakers, and being heard trains stealth
- Combat: defenders follow the swing coming at them, fighters walk to a target's floor instead of hitting through it, crowd fights 3x cheaper
- Ranged: bolts hit the original's hull boxes, crossbow reloads pause instead of restarting, bolt tracers
- Slavery: slavers cuff, strip and carry captives, workmasters work their slaves, escaped and ex-slaves, torture racks
- Prisons: release rounds and freed prisoners as the original, Lock / Unlock on own cages; lockpick and stealth KO pointers show their chance
- Towns: nests lay their eggs, loot and debris, ruined homes, artifacts, town machines and production chains, patrols that stroll
- Raids, campaigns, roaming squads, prosperity and town wipe-outs follow the original's rules
- Birds: flocks by biome that perch on buildings and features
- Building: repair broken doors, build in ruins, wall snapping to town walls, research paid from the benches round the camera
- Trade walks up like Talk and opens in talk range; any selected character in reach trades; fencing chance shown; bought animals are named
- Bought town houses are emptied of furniture, items and residents, and what you place in them joins the town
- Frame generation: DLSS (Streamline) or FSR 3, also on Linux; DLSS preset setting; render scale modes from Ultra performance to DLAA
- Graphics settings rebuilt: Faithful or Meitou looks with presets you can save and share, the same rows in the game and the launcher
- Meitou effects: blood on walls and floors (saved), decapitation, advanced ragdolls, sun-lit dust and smoke, KenshiNative's bloom
- Severed limbs and stumps bloody and skin-tinted; clothing colours from the character's or faction's scheme; belt-slot armour drawn
- Performance: navmesh with half the polygons and faster path searches, cheaper terrain, UI and characters, fewer GC stalls (#124)
- Memory: object meshes about half the size; under VRAM pressure textures load smaller instead of not at all, so 4 GB cards show the start town
- Loading: character LOD and colour map disk caches; the loading screen waits only for what is near the camera
- Navmesh: map features walkable (Mourn, Swamp Village), sealed interiors joined by their doors, half-unit steps (#357, #358)
- Controls: rebindable mouse buttons and squad number keys, Fast and Fastest speed sliders, enhanced hardware mouse, camera speed and invert
- In-game Feedback button: sends a screenshot, save and log as a GitHub issue
- Simplified Chinese; crime names and run-time messages translated; translation mods no longer break new games (#200)
- Launcher 1.5-1.9: Continue the last save, mods From save, the mod list saves itself, Arrange by dependencies, resizable window
- Audio: sound on GOG installs (#336), output reopens on a device change (#309), mining sounds for NPC workers
- Fix sunk cannibal cages (#258), FCS prosthetics (#224), high heels sinking (#126), Hub walls in the Shinobi tower (#111), AMD spikes (#197)
- Fix the indoor camera bobbing (#204), carried animals falling off (#176, #307), miners working from afar (#332), swimming on sunken floors (#345)

## v0.16.0

- Sky arrival: new games and loads fly in from the sky, the hour running forward to the destination's
- Autosave on by default: every 10 min of unpaused play, three rotating slots, with a toggle and slider on the Gameplay page
- Disguises: uniform level, lookers seeing through it, the uniform faction in aggro, panel rows; blown disguises are saved
- Stats window shows every skill's Stats Affected values as the original (work rates, aim, first aid, yield, smithing, dodge and more)
- Inventory: race and lost-limb slot limits drawn red and refusing drops; closed slots also refuse trade, loot and storage equips (#98)
- Stolen items lose their owner mark when handed to the owner's faction; slaves are chained when sold
- Fists reach and hit with the FISTS item's length and multipliers; Fixes setting for the original's weak punch reach (on by default)
- First aid: leg-loss knock-out, splint kits, medics in a fight; kidnappers keep and cage their captives
- Power: generator and battery output scale with health; rain collectors produce with the rain; broken machines read Broken
- Player animals chase, play and race to downed bodies; travelling platoons with slaves ship them to a camp
- Faction tab lists only the factions you have met; Diplomat status entry; faction rename refuses taken names
- Homeless patrols stop outside town gates; shoppers only pick public shops; followers path up to a leader on another storey
- Import: saves older than 0.90.0 disable Reset, Buildings, Research and Dead NPCs
- Launcher 1.4.0: Graphics tabs with every setting, quality presets with hardware Detect; Launch as Kenshi on Steam on first start (Windows)
- Linux: DLSS through NVIDIA's NGX client; camera rotation locks the pointer; Alt+Enter and primary-monitor fixes (#96)
- Graphics: ground parallax and displacement as Faithful/Meitou switches, default ground relief depth 30 cm
- Overview, research, tutorials, faction panel and machine windows laid out as the original
- Fix body parts showing through worn hide parts and mod race editor files in Workshop folders (#93)
- Fix walkers passing through Hub ruin walls, bolts and gibs losing their texture, and the loot window overwriting the player's tooltips
- Fix interior bed selection and the rotation marker showing in the free camera

## v0.15.1

- macOS: native Metal renderer on Apple silicon, chosen by the launcher (Auto, Metal or Vulkan via MoltenVK); no Homebrew needed for Metal
- Combat follows the original: scored target re-pick, Passive self-defence, Hold attacks on sight, NPCs fight Ranged, stagger interrupts orders and tasks
- Close-in fighters move by the original's force-based steering (band, repulsion, strafing), with attack zones, side steps that face the target and block slots freed as the original
- Mates join a fight only for a protect goal and an attacker within range; unreachable targets are dropped after 20 s
- NPCs whose target hides behind a door bash it in as the original's planner does; door blows depend on the door's construction progress
- Stealth KO XP as the original: x0.07 on a prisoner, none for a miss on a fighting, aware target
- Purchased ruined town houses are restored through construction jobs, and what you build in them saves correctly
- New game as the original: start faction relations, start town draw with fallbacks, discovered towns of the start biome, start squad characters, research and the day-1 10:00 clock
- Pause: movement, combat, first-aid and door/cage orders apply while paused; a second shortcut click closes its overview tab
- Pick Up works on standing squad mates: lifted awake they ride until put down (#74)
- Dead player characters leave the squad and the next member leads, saved and loaded as such (#70)
- Said dialogue lines and replies are logged in the Overview's DIALOGUE tab with the original's colours (#76)
- Meitou's own texts are translatable (.po catalogs), with Brazilian Portuguese as the first (#80)
- Graphics: Ground relief and Light shafts quality settings, scaled by the quality presets; Low turns ground relief off
- Fix towns unloading while one of their squads chases you, so chasers no longer vanish (#57)
- Fix Hive huts and other doorless interiors being unreachable on the navmesh (#71)
- Fix GC stalls under Proton and a crash placing character parts (#78)
- Fix full screen not starting on Wayland (#77)
- Fix neighbouring buildings flickering when town repairs start
- Fix the HUD's Toughness XP showing 1x for a whole character where the original shows 3x (#82)

## v0.15.0

- Linux and macOS builds (linux-x64, osx-x64, osx-arm64) alongside Windows
- Production: wells, farms with growing crops, mines, research benches and repeatable research, crafting benches with queues, quality and criticals, refiners
- Power: generators, fuel, batteries, wind generators driven by the region's wind, and town power sharing; fans, spinners and wind blades turn
- Job lists as the original: operate, haul, build, medic, rescue, bodyguard, training dummies, corpse disposal and more, with the AI tab and squad AI options (Heal, Rescue Allies, Share Food, Shoot first...)
- Automatic machines work unattended; operators haul outputs to storage and fetch inputs; building upgrades and downgrades
- Your outposts get the town panel (rename, Open to public, research, power and battery bars), and public outposts draw traders
- Squad management: squads tab to add, rename, delete, reorder and swap members; followers keep the original's formations
- Beds: Sleep and Put in Bed orders, bed rent, town house purchases, and NPCs sleep in their homes' beds
- Turrets fire: gunners aim and reload, town guards man turrets when enemies are near
- Containers and storage windows, loot window with the whole inventory, drag items onto the ground, ground item labels on Alt, and stealing
- Trade: buyback, slave trading, bag and backpack trading, stock kept per shop container; prices from the trader's town culture
- Full item tooltips: armour, weapons, crossbows, limbs and food, with grades, values, resistances and crafted-by
- Combat as the original: attack technique choice, attack slots, initiative, circling, chase give-up and pursuit; right click switches targets mid-fight
- Stealth: the original's 3D arrows over noticing NPCs, the light-level icon, and gear and crawling factors
- First aid: kits drain as the original, NPC medics treat prisoners, and knockouts follow the original's KO point and coma rules
- Captives: cannibals eat prisoners, slavers turn captives into slaves and work them in mines, occupiers hold towns, refugees flee home
- Dialogue: much more of the original's conditions and actions, squad memory, NPC-to-NPC conversations, faction ranks (join the Shinobi Thieves), police talk and bail
- Relations change from blows, deaths, cagings and first aid as in the original; trespassing and witnessed assaults
- Weather affects characters: dust, acid rain and ground, gas and worn protection
- Animals age and grow, pack beasts spawn with their bags, and animals can be bought
- Character editor matches the original, with .bod2 import and export and stat-driven bodies
- Language selection with the game's translations
- Import game: start a new world from an old save
- Graphics: subsurface scattering on skin, ground and rock relief (parallax and displacement), SMAA, blood decals on the terrain, campfire and torch effects, carried lanterns, quality presets and ambient light sliders
- Audio: doors, machines, footsteps on building floors, prospecting and research sounds; voice cap slider
- Faithful mode: the original's splash screens, loading screen, title windows and fonts; a Fixes page for vanilla bug fixes
- Performance: big battles, threaded pathfinding, the next world tick runs during the draw, faster blood and posing; default frame cap 150 fps
- luckyren Mode: fatal hits burst the character
- Saves keep the camera, container contents, blood decals, shop stock and more
- Navmesh: many stairs, doors, gates and roofs walkable, no more walkers under houses or stuck off the mesh
- Fix bounties losing an hour on every save and load
- Fix a rare crash at load in the ragdoll warm-up, and a crash at speed 5 with caged characters
- Fix character creation keeping a race the start doesn't offer
- log.txt keeps its lines after a hard reset

## v0.14.1

- Fix the main menu never appearing on slower GPUs (integrated graphics, GTX 1050 Ti class): it now opens after 5 s of ready content even when frames are not smooth
- Fix loading hanging on cards short of video memory: content held back by memory pressure is no longer waited for
- --low-end now takes effect in the game: the saved graphics settings no longer override it, and it does not overwrite them

## v0.14.0

- NPCs whose target hides behind another faction's locked doors bash the door in
- Slavery: put shackles on downed or caged characters; slavers enslave a carried captive; slaves can escape, be recaptured or freed, and their state is saved
- Town shops sell from the storage containers in their building, stocked and paid like the original
- Squads that keep prisoners start with them locked in their home's cages
- Town AI sits on chairs, stools and benches, facing the way the original does
- F10 debug menu: teleport, spawn NPCs, give items and money, heal, damage, max out skills
- Name tags over your characters as in vanilla: game font, stealth icon, brackets when selected
- Terrain, grass and rocks are cut away inside buildings you look into
- Pick up items from the ground with right click; ground items are saved
- Navmesh: Storm House and watchtower upper floors, the Longhouse ramp and the L-House and Y-House doors are walkable; walkers no longer drop through floor holes
- Clicks land on wall tops and ramps; characters inside closed buildings no longer catch the pointer
- Shift+F11 shows the navmesh debug view

## v0.13.0

- Recruiting: NPCs who offer to join (hires, freed prisoners, escaped slaves, unique recruits) join your active squad, a new squad when it is full, up to 30 characters
- Swimming: characters swim in deep water with their own speeds and animations, gain swimming XP, and walk along the seabed in shallow water
- Limbs: severed limbs leave stumps and fall to the ground; fit or remove prosthetics in the limbs window; stumps and prosthetics are saved
- Shackles: shackled characters can pick, cut or break them, and they are saved; bounty desks pay for a carried bounty target and the guard cages them
- Town AI wanders, shops, sits at bar seats and mans town turrets, chosen the way the original game does
- Portraits match vanilla: hurt flash, faded when down, combat, hunger, slave and prison states, and each character keeps its portrait in saves
- Click a building to see its name, type, town, doors and shop in the HUD
- Trader window matches vanilla: 18 x 18 stock and lighter item cells
- UI fonts resize like Kenshi's and render crisper; item fill bars match vanilla
- Navmesh: Shark's stilt-house stairs reach their decks, and the walkable area no longer changes with load order

## v0.12.2

- Meitou UI is the default again

## v0.12.1

- Fixed a crash on loading a save (door update on the empty world state)
- DLSS is the default anti-aliasing (TAA where DLSS is not available)

## v0.12.0

- Audio: ambience, biome music, the title theme, interior reverb and building emitters, footsteps, combat, voices, task and interface sounds, with an Audio settings page (volumes, music frequency) and pause ducking
- Dialogue: Talk verb and conversation panel with choices, conditions, effects and locks; speech bubbles for ambient lines and campaign announcements
- Campaigns: war managers, rolls, gathering, phases and assaults, columns with leader trails, negotiation talk, and saved war state
- Population: town and nest pools that grow and regenerate, stored platoons for unloaded towns, off-screen fights and healing, roads for roaming squads, and "Wild squads stay" (Faithful off, Meitou on)
- Unique NPCs are made once (replacement or nobody) and their death and capture states are saved
- Kidnapping: raiders and cannibals lift the downed and carry them to their cage; rescued or escaped victims are free
- Doors: leaves slide open and shut, walkers open closed doors and stop at locked ones, and an Advanced "Doors close behind" setting closes them 5 s after the last passer
- Camera follows the original's pan, zoom, turn and tilt rates, input smoothing and edge scroll; the character editor has its own scene with orbit
- Inventory charge bars on food and tools; trade: right click buys or sells one unit (Shift the stack) and buying equips into a free slot
- HUD: inspecting another faction's character keeps your selection; the build button works and B opens the build window; Tab changes squad
- Hover label removed; the outline is white unless the faction is hostile
- Advanced setting "luckyren Mode" (stored only, no effect yet)

## v0.11.0

- Building: build menu with placement ghost and queue, construction sites with builders and material delivery, dismantling refunds, wall lines with shorts, connectors and wedges, and player outposts; buildings and research are saved and loaded
- Crime and jail: guards fine or arrest wanted player characters and cage them, sentences, bail, bounty hunters and claiming bounties, lock picking, and locks on doors, cages and containers
- Ragdolls: full physics ragdolls for knockouts, deaths, carrying and getting up
- Stealth: sneak animations, NPC spot meters, stealth XP, sneak-up knockouts and indicators for who is noticing you
- First aid: Splint Injuries order and splint kits, and first aid on your own characters
- Combat: Ranged keeps the crossbow up, Taunt draws fights, initiative and abort rules, and a "Late dodges and blocks" balance toggle (Faithful off, Meitou on)
- Map as in the vanilla game: orientation, zoom, camps, nests, town discovery and explored-place tooltips
- Hover outline and tint on the character under the cursor, picking over a whole body, and a Hardware mouse setting
- Damage floaters (Off/Simple/Full) and green heal numbers
- The game writes its output to log.txt next to meitou.exe, capped at 10 MB
- Fix: a roaming platoon that builds no squad no longer crashes loading a save
- Project website, with its Docker image built and published to GitHub Container Registry

## v0.10.0

- Meitou UI mode has a live title scene: the real world at sunrise near Okran's Shield, the sun turned into the view, both moons, a lone wanderer and the brush-stroke Kenshi logo; Faithful keeps the original title screen
- New games, Continue and loading saves use a slower, skippable camera transition through the stars, with lighting animated independently of simulation time
- Startup and scene loading keep the window responsive, show progress and tips, and warm the new view before play
- Load original Kenshi saves from the menu or command line, choose new-game starts, and return to the main menu without restarting
- Faithful HUD improvements: character portraits, inventory and trader item icons, floor controls and visibility, and squad selection/follow shortcuts
- Right-click character actions include trade, first aid, carrying, rescue and looting
- Known issue: an existing save-schema test reports an extra `campaign` field when comparing against some original saves

## v0.9.0

- Cinematic camera in the game: numpad shots and the timeline editor, now on F6 (F2..F4 are the game speeds), with keys saved apart from the viewer's; recording steps the whole game at a fixed 60 fps
- F7 hides the game's interface for clean screenshots and video
- Game: the viewer's Tab panel rows (time of day, VSync, full screen), Alt+Enter, and F9/F10/F11 placed below the HUD
- Characters: drawn weapons, feet grounded to their body shape, no more jitter far from the camera, cheaper level of detail and shadows
- Movement: faster turning, holding right click steers, and a path is kept when you re-order
- Sharper shadows: a 4096 shadow map by default, with a Tab slider for 1024/2048/4096
- Tab panel: a weather list replaces "Reroll weather", so you can pick any of the region's weathers for the season
- Ctrl+F1 flips each Faithful / Meitou switch in turn, one a second, so you can compare them
- Moving the clock back no longer leaves the old weather's fog behind (e.g. a dust storm hanging over the Hub)
- Red rain is drawn at half its opacity
- Faster: shadows and water cost less, and water work is skipped when no water is near
- Fights: factions turn hostile by their relations, with a leash and self-defence for an idle player
- First aid and resting: treat, rest and medic orders, automatic aid from NPCs, and medic XP while on the move
- Carrying: carry downed characters, rescue them, and loot everyone with witnessed theft (Ctrl/Alt+right click, J, K)
- Crimes and bounties: witnesses, police arrests and a bounty ledger
- Senses and fleeing: sight cone, hearing, squads sharing what they see, and characters running away
- Crossbows: reload by skill, aim spread, bolt flight, ammo and friendly fire
- Animals: drawn and animated with their own meshes, fur, size and clips, with natural weapons; wild squads and nests fill each biome
- Inventories: stack limits and backpack bonuses, with stacks split and topped up
- F5 quicksave and F9 quickload into Meitou's own slot
- `--duel` trailer scene: two Samurai fight at sunset on a cliff top
- New native in-game interface: front-end menus, inventory and map panels

## v0.7.1

- Plant layouts stay cached across updates: an update no longer makes plants fill in slowly on the first start unless the layout itself changed

## v0.7.0

- Night sky: Kenshi's two planets in the sky, and a new star field that twinkles and fades towards the horizon (Faithful keeps the game's)
- Planetshine: at night the big planet lights the land, and shadows and water reflections follow its light
- Night grading: at night dim colours shift towards a moonlit blue-grey, while lamps keep their colour
- Night air: a faint glow and planet-lit haze near the horizon; the planets are seen through the mist instead of cutting dark holes in it
- Volumetric clouds with cloud shadows that drift over land and water
- Clouds lit by the sun and the planet through their depth, with smoother cloud textures
- Light shafts and the sun's glint on water fade under heavy cloud and rain
- Water: see-through distance and clarity sliders, glint only where the reflection shows sky, swamp fog in the reflections, swamp ponds no longer turn teal
- No more straight band across distant water at sunrise and sunset
- No more DLSS streaks beside the sun while the clock runs, and shadows no longer shimmer as the sun moves
- Weather dust keeps up with the camera and blows with the wind; particle sizes match the game's
- Faster: global illumination, ambient occlusion, fog, light shafts, foliage and water all cost less, and the sky is skipped when fog hides it
- Fewer stutters while travelling: weather changes, uploads and memory are handled in the background (worst frame of a test flight 229 ms to 30 ms)
- The viewer starts in borderless full screen (Alt+Enter toggles it, --windowed for a window)
- Cinematic camera: numpad shots, an F2 timeline editor with timed keys and path recording, smooth flights, letterbox and fixed-rate video recording
- F9 shows an fps counter; grass reaches further
- The Meitou DLLs ship beside the exes, for code mods
- Many unused launch options removed

## v0.6.1

- Tab panel: sliders and checkboxes spread over three columns, so the panel no longer runs off the bottom of the screen
- Viewer: the time speed slider goes up to 240 game hours per real minute

## v0.6.0

- Light shafts: hills, buildings and trees cast shadows into the haze and weather fog, and ridges cast dark wedges into the sky towards a low sun (on by default, --no-shafts turns it off)
- Fog volumes such as the swamp's fog banks are darker where the sun is shadowed
- Morning and evening mist: a thin layer of air near the ground that lights up towards the sun, strongest at sunrise and sunset and gone by midday (Tab sliders)
- New default look: a tone map between the game's clip and ACES, so bright skies and sunlit sand roll off instead of clipping, plus a slight saturation and contrast grade (Faithful keeps the game's)
- Viewer: --time-speed and a Tab slider make the clock run (game hours per real minute)
- Viewer: --camera-code puts the camera at a code copied with Ctrl+C
- Fixed blotches and bands in the Fog Islands' fog

- Global illumination: on GPUs with ray tracing, light bounces between surfaces, so corners, interiors and the ground under overhangs darken and sunlit ground lights what faces it (on by default, --no-gi turns it off)
- Lamps: the game's outdoor point and spot lights now light the world
- F1 in the viewer (Shift+F1 in the game) turns all Meitou improvements off and back on, replacing the per-feature F keys
- Tab panel: tone map (clamp, shoulder, ACES), grading and heat haze strength sliders
- Tab panel: anisotropic filtering, texture quality, weather particles and particle density sliders; anti-aliasing can be turned off
- --low-end preset for weak PCs; render scale also works without an upscaler
- Various optimizations: simpler models for distant objects and buildings, cheaper shading where fog hides the scene, cheaper terrain, foliage, water reflections and far shadows
- Fewer stutters: at most one far shadow cascade is redrawn per frame

## v0.4.0

- Meitou water: ocean waves, sets of breakers that roll in as whitewater and wear away into lace, refraction, depth tint, caustics and glitter
- Rivers flow along their channels, with no waves or surf on them
- Swamp fog: the game's fog volumes, including the twisters' dust balls, now appear in the world
- Dense fog hides what is behind it, so foggy weather costs less to draw
- Ambient occlusion fades in haze and fog
- No white band at the horizon in overcast weather, such as the Vain's red rain
- Faster: plants and trees get simpler models in the distance and are skipped when something blocks them, far shadows are cached, and weather particles are drawn at lower resolution
- Second and later starts load the swamp's plants in about 1 s instead of 25 s
- Tab panel: slider for how far the simpler plant models start
- F11 shows frame time (mean and max) and triangles per frame
- Fewer stutters when tree billboards are generated
- --log-spikes logs slow frames, --tiered-jit and --pgo test .NET JIT settings, --bench runs benchmark views

## v0.3.0

- Weather: the game's weather schedule per region and season drives the sky, clouds, fog and heat haze; Tab panel button rerolls the weather
- Weather effects: rain, ash and other weather particles, fog banks, wet ground, objects and plants in the rain, dust on buildings and rocks, rain ripples on water
- Cloud layer drawn like the game's, drifting with the wind
- Animations: smoother blending between moves, the game's movement and attack speeds, combat clips, stumbles and falls
- Landmarks cast their shadows however far away they are
- Trees turn into billboards at the normal distance but are drawn as far as before; rocks and ruins keep their full meshes to 12000
- Characters no longer look dirty from ambient occlusion
- Low-end GPUs: shadow filter setting (Tab, --shadow-filter) and the shadow distance slider goes to 0 to turn shadows off
- Faster: weather particles, and small plants no longer drawn into the far shadow cascades
- Sandbox mode (--sandbox) for testing movement and animations on a flat grid

## v0.0.2

- The world comes alive: the Hub's residents, bar patrons and roaming squads walk around with walk, jog, run and idle animations
- New game: pick a start, select your squad with a click or a box, right-click to move (Shift queues orders), HUD with health, skills and inventory
- Pathfinding on a navmesh, through building doors and interiors
- Characters drawn with bodies, clothing, hair, weapons and facial expressions; crowds use generated detail levels
- Bodies and medical state, stats and XP, encumbrance, eating; first melee combat (attacks, blocks, armour, knockouts)
- Game keys: F10 key list, F11 statistics, F12 profiler, F8 / Print Screen screenshot, Shift+F1.. the Faithful / Meitou switches
- Tab panel: Faithful / Meitou switches as checkboxes (saved), "Delete billboard cache" button
- Faster terrain and tree billboards (about 15% less GPU time per frame in forests)
- Small plants drawn to 3500 (was 800); large trees and rock stacks stay full meshes to 12000 before turning into billboards
- Viewer: fps in the window title; long F11 lines wrap instead of running off the screen

## v0.0.1

- First release: the game (meitou.exe) and the world viewer (meitou-viewer.exe)
