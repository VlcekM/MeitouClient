# Launcher changelog

Released with tags `launcher-v<version>` by `.github/workflows/launcher-release.yml`; each release needs its `## v<version>` section,
grouping `- ` bullets under `### Category` subheadings (omit subheadings only for tiny single-topic releases).

## v1.36.0

### Servers and mods

- Added **Direct Connect** to the Servers tab. Enter a host, address or invite link to join an unlisted server. The launcher remembers the last address.
- Kept chat channels, ignored players and voice mutes when joining the same server by name, gateway or direct IP.
- Added **Clear cache** for multiplayer mod downloads. Installed mods and Steam subscriptions stay intact.
- Moving the data folder without caches now skips multiplayer mod downloads too.
- Removed the recommendation for SavageBulldog's Nitoryu port. The launcher still recommends dxseba's port.

### Settings

- Resetting graphics now keeps the default preset on the next launch.
- Graphics fields display translated units and accept both translated and English units (#4683).
- Corrected 36 German settings descriptions.

## v1.35.0

- Allowed the launcher to start on Windows without the Visual C++ runtime installed (#4657).
- Kept server list buttons stable under clicks while the list is loading (#4634).
- Saved and restored non-tier look settings in look presets (#4631).
- Preloaded the Steam overlay on Linux only while the Steam client is running (#4441).

## v1.34.0

### Servers

- Followed listed servers' DNS names over a single compressed server-list connection, cancelled direct probes on gateway replies, and cleaned up stale gateway mappings (#4415).

### Mods and launching

- Warned when the **Continue** save uses a different mod list than the active load order, and noted on the **Continue** button that it uses the save's own load order (#4297).
- Fixed macOS Steam Workshop mod discovery fallback when Steam's library path is unavailable.

### Updates and settings

- Added a manual **Check for updates** button on the Settings page.
- Added an option to uninstall older installed game versions.
- Guarded the high-budget memory clamp to macOS and reported why the launcher closes when a fatal error ends it.

## v1.33.0

### Servers

- Showed a verified shield badge and tooltip for the official Meitou Community Server in the server browser.
- Displayed verified server DNS names in the server browser and preserved favorites across IP changes.
- Added a padlock icon for password-protected servers in the server browser.

### Updates and compatibility

- Sped up launcher update checks by reading only the newest release feed (#4138).
- Dropped the macOS renderer selector and moved Apple Silicon Macs to ARM builds with Metal.
- Defaulted FSR upscaling to Auto (FSR 4 on supported AMD GPUs) and enabled FSR 4 frame generation on first hardware detection.
- Only linked a game log when the run wrote one, and explained Windows CET startup failures on older builds (#2928).
- Stopped Steam Workshop sync on stall or parent exit so Steam releases Kenshi (#3814).

## v1.32.0

- Sort the server browser by player count descending by default.
- Scan playthrough subdirectories when finding the newest save's mod list (#3761).
- Added the Hub spin benchmark scenario and updated the public benchmarks link to `meitou.martinvlcek.sk/benchmarks`.

## v1.31.0

### Mods

- Organize mods on a board with color-coded categories. Drag mods between columns and enable or disable a whole category at once.
- Scan enabled mods for conflicting records, overridden files and dependency problems. See which mod wins each conflict.
- Filter conflicts by mod, record or file, hide expected patch overrides and copy the report.
- Copy enabled mods from the current list or a saved preset for feedback, or copy a shareable load order for Paste.
- The compact two-row toolbar leaves more room for mods. Dragging shows the drop position and scrolls smoothly near the list edges.

### Graphics

- Faithful and Meitou have separate presets. Faithful shows original Kenshi settings, while Meitou also includes enhanced effects.
- Search across all Graphics tabs and see each setting's performance impact. Tabs and preset controls stay visible as you scroll.
- Selecting a preset shows its values immediately. Medium turns off terrain parallax (#3491, #3492).
- Added Potato to Graphics and the benchmark, and revised Low. Existing Low selections move to Potato to keep their previous settings (#3522).
- Manage custom visual styles and share codes from one menu. Fixed the blank selection for Faithful and custom styles.
- First hardware detection enables DLSS Frame Generation on supported RTX 40 series and newer cards. Saved choices take priority.

### Interface and startup

- Added Ukrainian (#3520) and smoother mouse wheel scrolling throughout the launcher.
- The server browser can read mod lists from newer server builds (#3627).
- On Linux, **Launch as Kenshi on Steam** now loads the Steam overlay (#3542).
- Fixed muffled headphone audio during video playback (#3513).

## v1.30.0

- Enable **Leave new mods disabled** to review new subscriptions and local mods before adding them to your load order (#3269).
- New mods stay visible under **Hide disabled mods** until you save the list. Ports you request through the launcher start enabled (#3269).

## v1.29.0

### Mods

- Copy and paste mod load orders, preview missing mods before applying and undo the last import (#3068).
- Hide disabled mods without losing their place in the load order. Moving enabled mods skips hidden entries (#2984).

### Interface and startup

- Adjust interface scale from 75% to 150% in Settings. Ctrl+0 resets it to 100% (#3009).
- Fixed a macOS startup conflict between Vulkan loaders (#3106).

## v1.28.1

- Fixed Refresh staying disabled after a server scan. If the server directory stalls, you can retry after 15 seconds.

## v1.28.0

### Servers

- Favoriting a server moves it to the top in every sort order. Removed the separate pin button.
- Click the mod count or info icon to see the server's load order.
- Join uses the server's mods for that session and preserves your usual mod selection.

### Continue

- Continue returns to the last multiplayer server when its join is newer than your latest save.
- See the live player count on Continue. If the server is unavailable, click again to retry.
- Continuing a local save uses its recorded mod order and tells you which mods are missing.
- Join and Continue ask before enabling disabled C# mods.

## v1.27.0

### Servers

- Added the Servers page to browse public multiplayer servers and launch directly into them (#2707).
- Search, filter (Hide full, Hide other versions, Favorites), sort by column, pin or favorite servers and view last-joined times (shared with the game).

### Mods

- Code-mod compatibility checks now judge against the selected game version's release and API range, and recognize API v10 (#2797).
- Marks Erei's `Copper Ore Drills` (and its translations) as built into Meitou.
- Endorses SavageBulldog's multiplayer ports for `Cannibalism`, `Sparring`, `Nitoryu`, `Lost Property Barrel` and `Skill Level Up Info`.

### Graphics and platform

- Graphics page keeps Reset enabled on older settings layouts so graphics can still be reset after a startup crash (#2600).
- macOS: passes Kenshi's Steam app ID when launching the game so Steam lobbies can connect (#2657).
- Linux: preloads PulseAudio before OpenAL Soft so launcher video audio is no longer missing on some launches (#3020).

## v1.26.2

- Mods page: fixed dragging a mod jumping the list scroll and undoing the move
- Fixed dark text on dark tooltips and flyouts (#2418)
- Combo boxes take clicks across their whole face, not only on the text

## v1.26.1

- Fixed transparent stripes in the launcher background on scaled (high-DPI) displays

## v1.26.0

- New look in the Meitou UI style: forged buttons, parchment tabs and a redesigned layout, drawn with Kenshi's own interface textures from your install
- Windows: Open folder buttons work for folders with non-ASCII names

## v1.25.0

- Windows and Linux: **Sync workshop** asks the running Steam client to update subscribed mods and refreshes the mod list
- Mods page: **Remove mod** (right click or Del) unsubscribes workshop mods through Steam and deletes local mods, after asking first
- Mods page: Move selected buttons move the selected mods up or down by 1 or 10 rows and scroll them into view
- Mods page: warns about a mods folder whose `.mod` file has a different name, which the game skips, and says to rename the folder
- Versions page: All, Nightly and Stable tabs; the newest nightly and stable builds are marked Latest nightly / Latest stable
- Settings: Join links makes the launcher open `meitou://` invite links; Copy invite link copies the link of the game you're hosting

## v1.24.1

- Linux: passes Kenshi's Steam app ID when launching the game so Steam play time is tracked (#2106)
- Code mods: recognizes API v5 and v6 manifests (`replacesScripts`, runtime terrain and map patches) (#1930, #2072)
- Localisation: updated translations for v0.26-v0.27 settings, including Chinese Faithful/original wording (#1925)

## v1.24.0

- Meitou's data (settings, saves, caches) follows the install folder; moving the install offers to delete the caches
- Mods page: Get missing ports asks once for the ports of every listed RE_Kenshi mod that lacks one; the port table scrolls
- Mods page: the port offer says to keep a mod and its port both enabled, and a row warns while one of them is disabled
- Mods page: each mod row shows when it was downloaded and when its installed version was updated on the workshop
- A mod declaring "MeitouCompatibleMod": true in its RE_Kenshi.json is no longer marked, hidden or offered a port as incompatible; an endorsed port still wins (#1780)
- Settings: Exclusive full screen (Vulkan, game v0.25.0); Sun shadows drop the pure ray-traced choice, as in game v0.24.4

## v1.23.0

- Look presets on Faithful too: Save as, Share and Paste under Faithful, one look list for both sides
- The look row lists the enabled mods' presets and writes a chosen preset's mod settings
- Faithful presets hold only the technique choices above Faithful's caps, as the game sets them
- Benchmark page: new stress-base scenario (camera and simulation segments on a 163-character base, for game v0.24.2 and newer)
- Double-clicking a version installs it, or selects it to play when installed

## v1.22.0

- macOS: launches the new engine `.app` bundle (Game Mode support), adds Metal benchmarking and Apple GPU tiers, and improves Steam Workshop sync (#1510)
- Reads the mod list of edited saves with type 16/17 FCS headers so they can continue from the launcher (#1490)
- Settings updated for v0.24.0: split texture quality, upscaler-aware anti-aliasing and render scale rows with SMAA quality (#1492), Metal GI, 2D skybox clouds (#1475), Drop from loot (#1470), and optional load-time armour clipping fixes (#1531)

## v1.21.3

- The Mods page offers more endorsed RE_Kenshi ports from the wishlist and recognizes either endorsed Sparring port when installed.
- The Benchmark page lists every known scenario before the first run, including Shark fly-by.

## v1.21.2

- Tooltips open beside the mouse pointer, never under it, so they no longer swallow a click on Main menu, Continue or other buttons near the bottom of the screen

## v1.21.1

- Benchmark page: added a "Benchmark settings" tooltip in the header listing the fixed display, quality, and isolation settings used during every benchmark run

## v1.21.0

- Benchmark page: single framed results table with scenario and tier tabs (including an All tiers overview whose rows open each tier's groups)
- Benchmark page: one Submit all button for all ready sessions, plus a first-time auto-submit prompt and saved "Submit results automatically when done" option (on by default)
- Benchmark page: machine id is now generated automatically per PC (hardware slug + per-PC hash, not editable) and the Machine name field is removed
- Benchmark page: Install works without ticking a benchmark or tier first, wider build dropdown, per-tier duration estimates, Recommended / All tier links, launch progress bar, and links to the benchmarks site and results folder

## v1.20.0

- Linux: first-start setup and Settings can add the AppImage to the app menu
- Benchmark page: Submit is enabled as soon as the machine id is typed; the machine name is optional

## v1.19.0

- New Benchmark page: installs the benchmark builds, runs their scenarios at the chosen graphics tiers (natively or under Proton on Linux), shows the results and submits them
- Flies Are Muted, Silent Corpse Flies and the fly buzzing mods are marked as built into Meitou (Audio settings: Mute corpse flies)

## v1.18.0

- Mods page: sort the list by load order, name, date added or last modified
- Hide incompatible RE_Kenshi plugins hides DLL plugins that Meitou cannot run
- Save current preset updates the selected preset with the full load order
- Ignored plugins and code mods have distinct subtitle colours
- Picking a language no longer crashes the launcher

## v1.17.0

- Mods page: presets sit above the list, with compact icon buttons and one Select all / none toggle
- Selecting a mod opens a sliding details pane with formatted workshop descriptions and unmet dependencies highlighted in red
- The mod list scrolls smoothly and shows its total and enabled counts from the first listing
- The launcher opens wider by default and remembers its window size, maximised and full-screen state

## v1.16.0

- Seven more RE_Kenshi mods are offered their workshop ports, by dxseba: Disarm, It. Tickles. Me., Kill Counter, Level Up Notifications, Speed Menu, Stack Sort and Taunt Expansion
- Character Highlight is noted as built into Meitou: its Alt outline is the Hover outline setting
- A search box filters the mod list by name or author, and the rows are more compact so more fit
- News videos have sound again (lost since v1.10.0)
- Settings, launcher.json and the mod list are written safely: an interrupted save keeps the previous file
- A mod whose header is cut short no longer breaks the mod scan

## v1.15.0

- Endorsed ports: an RE_Kenshi mod with a Meitou port on the Steam workshop names the port and its maintainer, and Get the port asks whether to subscribe now
- Subscribe has Steam subscribe to and download the port in one click (Windows with Steam Kenshi, macOS); when Steam cannot, it says why and offers the workshop page
- Proving Grounds is offered its workshop port, [Meitou] Proving Grounds by roscatoday

## v1.14.0

- Official ports: an enabled RE_Kenshi mod with a Meitou port runs the port in its place, and its row says the port runs on its own
- The Meitou mods suggestion lists each RE_Kenshi mod beside its Meitou mod in a table; built-in plugins say they are not run
- Changing the install folder in Settings asks whether to move the installed versions or keep them in the old folder

## v1.13.0

- Mods page: mods Meitou has built in say so on their row, and Loot-Scoot-Execute gets a suggested Meitou mod in its place.
- A covered mod notes when its workshop page has updated since Meitou checked it; other RE_Kenshi mods get a Request button.
- RE_Kenshi mods with file rebinds or sound banks say so on their row: rebinds are applied to the map files, sound banks load
  before the game's.
- Arrange and the details pane accept a header dependency named without ".mod", as the game's load order already did.
- The game language follows Steam's language override, and mods can ship their own meitou.po translations.

## v1.12.1

- Graphics page: an unchanged Faithful look no longer shows the "As the game ships" label.

## v1.12.0

- Mods page: Ctrl+click and Shift+click select several mods; dragging them or Alt+arrows moves them together.
- A mod that empties the file paths of mods above it (usually a stub patch in the wrong place) now says so on its row. The note
  suggests the mod probably belongs higher in the load order.

## v1.11.1

- A workshop mod's row on the Mods page has a link icon that opens its Steam workshop page with one click, in place of the double click.

## v1.11.0

- **Legacy macOS 13 packages**: separate `MeitouLauncherLegacy` installers for Intel and Apple silicon, built on .NET 10. The
  README's legacy download links work from this release on.
- **Sync workshop** on the Mods page (macOS): asks the running Steam client to download or update your subscribed Kenshi workshop
  mods and shows the progress.
- A double click on a workshop mod opens its Steam workshop page.
- Graphics page (macOS): Metal can run without MetalFX at a chosen render resolution.

## v1.10.0

- Built on .NET 11.
- The DLSS preset on the Graphics page shows only while anti-aliasing is DLSS.

## v1.9.0

- **Code mods just run**: an enabled code mod runs its own C# code, as in RimWorld; there is nothing to allow first. The Trust code
  mods checkbox is gone.

## v1.8.0

- **The mod list saves itself**: ticking, unticking or dragging a mod, Select all / none, a preset, Arrange and From save write
  `mods.cfg` at once, so the game always loads what the list shows. The Save mod list button is gone.
- **Trust code mods**: one checkbox on the Mods page, on by default, lets every code mod run its own C# code; off, they load as
  data only. It replaces the question at Play and the Code mods dialog.

## v1.7.0

- **Code-mod dependencies** on the Mods page: each code mod's row shows what it requires, loads after, is incompatible with and
  which Meitou version it was built for; a mod that will not load in the current list says why ("Will not load: ...").
- **Arrange** button: proposes an order where each enabled mod loads after the mods it needs; nothing moves until you accept.
- **Refresh** moved to the top right of the Mods page, in place of the mod count, which could stay stuck on "Loading".
- Continue's label, the Mac renderer and memory choices, and the status lines of the folder browse and move steps are translated now.

## v1.6.0

- **Continue** on the Play button: starts the newest save straight away, with its name under the button. It only starts when the
  save's mods are the ones you have enabled; otherwise the status says which mods differ. Play beside it reads **Main menu** over
  the version it starts.
- **Render scale modes** on the Graphics page, as in the game: Ultra performance to DLAA from a drop-down, or Custom with the
  slider. The slider always shows the chosen mode's value and moves only under Custom. Ultra quality (0.83) is a mode now.
- The default and High presets render at Quality (0.67) scale.

## v1.5.1

- A mod that ships both a Meitou code mod (`meitou.json`) and an RE_Kenshi plugin no longer says its DLLs are ignored: its row
  shows only the code-mod note.

## v1.5.0

- **Simplified Chinese** texts for the launcher and Meitou's own game menus.
- **Every label is translatable now**: the texts the launcher builds at run time (statuses, tooltips, counts, the Graphics page's
  rows and the download and install lines) and the tooltips and placeholders the layout sets. A translated label no longer goes
  back to English on a language switch.
- **Look** row on the Graphics page, as in the game: Faithful or Meitou, its example looks or your own, with **Save**,
  **Save as**, **Share** (a code to paste on Discord), **Paste** and **Delete**. The presets are the same files as the game's.
- Each effect is a **Faithful | Meitou** switch, as in the game, with what each side does in its tooltip; other on / off
  settings read **Off | On** the same way. The "Game default" choice is gone.
- **Harmonized settings**: choices are drop-downs (anti-aliasing, texture quality, water reflection...), amounts are sliders that
  always go right for more (terrain detail is no longer backwards). A look setting you changed shows its name in brass with
  a **Reset** link back to the look, instead of a Default button on every slider. Reset graphics stays at the bottom of the page.
- **Bloom** is an effect you switch on, with its strength under it.
- The Graphics tabs follow the game's pages, one per subject: Lighting, Sky & weather, Colour, World, Characters. Each feature
  holds all its settings: Shadows has its distance, map size and filter; Water its reflection; Light shafts and the terrain relief their quality.
  Each feature is one row, with its own settings folded under it behind an arrow.
- Shows with game releases from the next one on.
- The window can be **resized** from its edges and corners on Windows.
- Scroll bars match the launcher: a brass thumb on a dark track, no arrows. A page keeps its scroll bar's room, so
  its rows no longer shift when the bar appears.
- **Mods from a save**: the Mods page's **From save** button lists your saves and applies the mods a save was made with, in its
  load order. Like a preset, it doesn't save until you Save or Play.
- **Code mods**: Play asks before a mod may run its own code, with a box per mod, **Trust all** and **Data only all**. The
  **Code mods** button lets you change those choices later.
- On Windows, the first-start dialog asks whether to **launch as Kenshi on Steam**.
- The mod list loads in the background, so the window opens at once even with a large workshop folder.

## v1.4.0

- The Graphics page has **every graphics setting** of the game's Tab panel, sliders and Faithful / Meitou switches,
  on **tabs** like the game's pages: Display, World, Lighting, Water, Effects, Skin.
- **Quality preset** (Low, Medium, High, Ultra): the game applies the one you pick when it next starts. Low is the same as
  `--low-end`.
- **Detect** picks the preset for your graphics card, memory and processor. A fresh install does this by itself once;
  settings you already have are kept.
- **Type a value** into a slider's box instead of dragging (Enter to set, Esc to undo).
- Shows with game releases from the next one on.

## v1.3.2

- **Launch as Kenshi on Steam** (Settings, Windows): turn it off to start the game without Steam treating it as Kenshi,
  so no Steam overlay and no Kenshi play time. On by default, as before.

## v1.3.1

- Texture quality's slider now has **Maximum on the right**, like every other slider. Your saved setting stays as it
  was. Shows with game releases from the next one on.

## v1.3.0

- **Videos in news posts**: a post can show a video, as its cover or in the text. It shows the first frame with a play
  button, and only downloads when you press play. Pause and resume with a click or Space, skip 10 s back or forward with
  the buttons or Left/Right, and seek anywhere on the bar. Videos play with sound.
- A video cover can have a **Full video** button that opens the full-quality video in your browser.
- News pictures now fill the post's width (without being blown up past their size), and the date and author sit on
  the right of the title.
- Scroll bars always show at full size.
- The launcher window opens taller.

## v1.2.1

- **Report to the roadmap**: the system picker has a search box. Type to filter the list, arrows move the highlight,
  Enter or a click picks, Esc closes the list.

## v1.2.0

- **Report to the roadmap** under the launcher version: tell the Meitou roadmap that a system works or is broken. The
  report carries the version, platform and whether mods are on, and optionally the end of that version's log.txt.
- **Language** in Settings: switch the launcher to another language, with Brazilian Portuguese as the first. It also sets
  Kenshi's language for the title and settings screens (#80).
- Steam copy on Windows: Play starts Meitou as Kenshi for Steam, so the Steam overlay and play time can work (not yet
  confirmed in a Steam run).
- An update is offered only for a release newer than the newest one installed, and installed versions always stay in the
  Versions list.
- macOS Apple silicon: first start and Settings → Renderer offer **Auto**, native **Metal** and **Vulkan (MoltenVK)**. Auto
  uses Vulkan when its loader is installed and Metal otherwise, so Homebrew is no longer required.
- macOS Vulkan gets only the Vulkan loader from Homebrew, so Homebrew's image libraries can no longer break the game.
  Settings shows the Homebrew command and checks for the loader.
- First start explains that Kenshi is required and links to a guide for getting it on macOS; Find also searches the macOS
  Steam, CrossOver and Whisky folders.
- A game version that only supports Vulkan no longer offers Metal.
- macOS Metal has a **memory budget** in Settings: Safe, Balanced, or High on Macs with 16 GB or more.

## v1.1.2

- When there are two nightly builds on the same day, the Versions list marks the second one "#2" and shows them in order.
  Before, the two looked the same and could appear in the wrong order.

## v1.1.1

- Nightly builds now come twice a day; the afternoon build shows its date in the Versions list like the morning one.

## v1.1.0

- The launcher updates itself: at startup it installs a new launcher version and restarts into it. Turn this off in Settings
  with "Update the launcher automatically"; the update button stays for doing it by hand. Updating to 1.1.0 itself still
  takes one click on that button.

## v1.0.4

- macOS: Play starts the game again instead of it exiting at once because the Vulkan loader wasn't found. The launcher now
  hands the game Homebrew's library folder and the MoltenVK setting it needs (#20).
- macOS: without the Vulkan loader installed, Play says how to install it instead of starting a game that closes at once.
- When the game stops with an error, the status line says so and where its log is.
- While the game is running, Play says so instead of starting a second copy that would overwrite its settings and mod list.

## v1.0.3

- A new launcher version shows an update button in the title bar, on every page; the status line no longer loses the notice.

## v1.0.2

- macOS: the launcher starts again instead of crashing at launch (#16).
- Linux: the AppImage runs on older distributions (glibc 2.35 and newer, e.g. Ubuntu 22.04).
- A Ko-fi button in the News bar for supporting the project.

## v1.0.1

- Reads every page of GitHub releases, not only the newest 100: old game versions stay installable and the launcher's own
  updates are always found.

## v1.0.0

- First release: installs game releases from GitHub (stable or with pre-releases), with a cancellable download and a SHA-256
  check; starts the game with the chosen Kenshi folder.
- Mod list like Kenshi's launcher (enable, drag to reorder, `mods.cfg`), mod presets, RE_Kenshi plugin mods marked.
- Looks like Meitou's own settings: plates, Exo 2 from the Kenshi install, its own title bar.
- Windows Setup, Linux AppImage and macOS packages that update themselves from new launcher releases.
- One Native AOT executable per system: no .NET runtime or DLLs beside it.
