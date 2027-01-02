# UI screens

Original MyGUI stack/resources/layouts, MainBar/Overview and menu/inventory/trade/dialogue/build/
tutorial binary research. Catalog and named checks below. Current native compatibility:
[MyGUI](../formats/mygui.md), [parity](../faithful-ui-parity.md), [native API](../native-ui.md).
Input/action encoding: [ui-input](ui-input.md); gameplay backends are independent of UI appearance.

## Title artwork and location

**Unknown:** an exact playable-world location matching the cover/poster composition (wanderer,
flared ruined tower, moons). [Lo-Fi's wallpaper page](https://lofigames.com/kenshi-desktop-wallpapers/)
publishes the image without a location. **Observed:** [community discussion](https://www.reddit.com/r/Kenshi/comments/znnfwj)
describes it as artwork and suggests several different towers; this is not developer confirmation
that the scene is absent from the map.

**Verified against the installed base placement layers using `WorldLevelData.Buildings()` and
the merged building database:** the Watchtower record `4104-D-TwoStorey.mod` has placements
`2-rebirth-INGAME` in zone 19.13 at approximately X=-57608, Z=-86364 (nearest town: Burn's Tower)
and `2-Newwworld-INGAME` in zone 24.31 at X=-36274, Z=-707 (nearest town: Dust King Tower).
These are inspection candidates, not verified poster matches. Searching tower names/mesh paths
and their placements does not establish that every differently named ruin has been checked.

**Observed (file search of the install and `data/gui/images/kenshi_images.xml`):** the brush-stroke
"Kenshi" wordmark has no file of its own; it is painted into the title backgrounds
`data/gui/gfx/title_screen1/3/4.dds` (1920×1080). Meitou therefore ships the logo itself
(`assets/branding/kenshi-logo.png`).

## Flow and data

Main menu → start selection/character creation → HUD, with save/load/import/options and pause
state handled separately. Layout/widget resources do not imply all controls are implemented.
HUD consumes selection/inspection, medical/stats/skills/extended values, faction/state and squad
portraits; inspecting another faction fills the panels with its information only (the player's selection stays: a player character is always selected in the original per playtest notes, **Observed** only). Player commands must still target own squad.
Overview separates squad/faction/map/AI/jobs/research; inventory/trade needs footprint/quantity/
charge/prices/ownership/fit validation; dialogue/build/tutorials have distinct state/controllers.

Keep original widget IDs/skin/fonts/resources for GUI mods. Meitou styled mode is independent;
do not treat one mode's visual audit as the other's coverage. Table catalog and HUD/icon notes
retain new measured fields and current implementation limits.

### 2. Screen catalog

Addresses are the class constructor or layout loader (**Observed** unless noted). Layout names are **Verified**: each
`.layout` string is referenced by exactly the listed function in strings.tsv, and 49 of the 52 layout files are
referenced at all. Class names are RTTI names (**Verified** in rtti.tsv) except Splash, MapScreen and MessageBox,
which are descriptive (RTTI knows `MessageBoxManager::Box`; the constructor of a MessageBox is FUN_1406e70a0).

| Screen (class) | Address | Layout | Layer | Data shown |
|---|---|---|---|---|
| TitleScreen | 140918ef0 | Kenshi_MainMenu | Main | Continue, New game, Load game, Import game, Options, Credits, Exit (captions upper-cased, [Title screen and its windows](#title-screen-and-its-windows)); version text "Kenshi 1.0.68 - x64 (Newland)" |
| Splash | 140916140 (constructor), 140913720 (per-frame fade) | no layout file: widgets built in code from the image sets `Kenshi_Splash_Logos` (texture `physSplash.jpg`, 1024 x 768) and `Kenshi_Splash_LoFi` in `kenshi_images.xml` | - | logos, see [Splash](#splash) |
| EscMenu | 1409180e0 | Kenshi_MainMenuPopupPanel | Main | New game, Save game, Load game, Options, Exit, Resume (captions upper-cased, [Title screen and its windows](#title-screen-and-its-windows)) |
| Options | 1403ec4f0 | Kenshi_OptionsPanel | Window | `OptionsTab` TabControl, `CloseButton` "Close", `DefaultButton`, `TooltipPanel`, caption "Options"; the tabs are built by `FUN_1403f0260` (**Verified**, its string literals in order): General (Tutorials with Reset Tutorials, User Save Location, Auto save, Show character names, Show movement / rotation marker, Edge scrolling, Language censorship, Show damage floaters, Font Size, Fast zone hopping), Gameplay (Squad size multiplier, Difficulty settings, Town attacks frequency, Dismemberment), Graphics (Full Screen, Border, View Distance, Terrain Detail, grass / foliage / NPC / objects / feature / distant-town ranges, Water reflection, Shadows, Blood, Decal range / resolution, Harpoon limit, HeatHaze), Audio (the six volumes, Music Frequency), Controls (Invert X / Y, Swap mouse buttons, Hardware Mouse, camera speeds, then Key bindings: Selection, Issue command, Pause, ... Highlight Items, ... Build mode keys, Tools: Toggle game editor, Rebuild navmesh, Reload biome data), Defaults, Active mods; each panel is a `DatapanelGUI` (vtable `+0xc0` sets its panel number 1, 0x22, 0x17, 0x18, 0x19, 0) whose rows are `DataPanelLine_*` objects. **Verified** (`FUN_1403e7550`, the Defaults button's handler): Defaults puts every key binding back (`FUN_1403636c0` on the input manager, then each key line is refreshed), nothing else. **Verified** (`FUN_1403f0000`, key lines): a click makes the line wait (the panel holds it, `FUN_1403e7220`); Esc cancels, a modifier alone is ignored (it joins the next key's code), any other key or mouse button (taken on its release, swapped by `swap mouse buttons`) becomes the binding, and an action that held it gets this line's old one (a swap, keys and buttons alike). **Verified** (`FUN_14082b010` key 1, then the in-game close-all routine `FUN_140917120`, which calls the panel's hide `FUN_1403ee820`): Esc on the options window runs the same hide as the Close button (`FUN_1403eb3c0`, which adds the click sound and the font re-apply `FUN_1403e81a0` before it): a key line waiting is cancelled, then `settings.cfg` is written (`FUN_1403eca90`) and the window hidden; nothing is discarded (every row applies when changed) and no sound plays. General's User Save Location is a tick (`FUN_1403f0260`; tooltip "Save games to user directory instead of the kenshi install path. Current location: {1}") that moves the save root, see [save.md](../formats/save.md#where-saves-live). The `settings.cfg` reader `FUN_1403e84f0` names the options (Dismemberment, Show names, Edge scrolling, view and terrain ranges, grass, shadows, the six volumes, Auto save, squad / population / raid multipliers...) |
| NewGameWindow | 140917530 | Kenshi_NewGamePanel | Window | start-off title, description, Difficulty, Cash, Play Style; Begin / Advanced options / Cancel |
| NewGameOptionsWindow | 1409151d0 | Kenshi_AdvancedOptionsWindow | Window | difficulty sliders, see [combat.md](combat.md), [character-stats.md](character-stats.md#new-game-advanced-options-that-change-these-mechanics), [buildings-production.md](buildings-production.md#construction-tick) and [factions-squads-towns.md](factions-squads-towns.md#population-and-contents) |
| LoadGameMenu | 140480b50 | Kenshi_LoadGamePanel | Window | save list, info panel, "Reset squad positions" |
| SaveGameMenu | 140481ed0 | Kenshi_SaveGamePanel | Window | name edit box |
| ImportGameMenu | 140481130 | Kenshi_ImportGamePanel | Window | ticks: positions, buildings, research, dead NPCs, relations; Advanced options; the import kind of the save request is described in [save.md](../formats/save.md#save-requests-fun_14047c310) |
| LoadingWindow | 14091a280 | Kenshi_LoadingScreen | Top | picture, "LOADING" with dots, a tip ([Loading screen](#loading-screen)) |
| MainBarGUI (HUD) | 14072d3b0 | Kenshi_MainPanel | Middle | see section 4 |
| Overview (ManagementScreen) | 14049f5b0 | Kenshi_OverviewWindow | Window | tabs Map, Faction, Research, Craft, Squads, Messages ("DIALOGUE"), AI |
| MapScreen | 140490210 | in Overview | - | world map, markers ([Map](#map)) |
| ProspectingWindow | 14049c2e0 | Kenshi_ProspectingWindow | Window | resource lines (`Kenshi_ProspectingWindowResourceLine`) |
| CharacterStatsWindow | 1408ba700 | Kenshi_StatsWindow | Window | Attributes, Skills1..4, Statistics, Description1/2 data panels |
| Inventory (character) | 1401538e0 | inventory layouts | Window | slots: back, shirt, head, legs, boots, armour, main weapon, hip weapon, belt, backpack_attach, ARRANGE, LIMBS. Meitou adds a per-character corner visibility toggle on each enabled worn armour/clothing/belt/backpack (and mod-added) slot of the viewer's own faction characters, and on each open prosthetic slot of the limbs window (a hidden prosthetic is drawn as the natural limb; a stump stays a stump) (`SetSlotHidden`, saved under `meitou hidden slots`), persisting when empty or swapped without changing stats or appearing on looted characters. On the `head` slot when unhidden headgear is worn by a character with hair, Meitou adds a hair toggle beside it (`SetHeadgearHair`, saved under `meitou headgear hair`) to override whether hair renders under that headgear |
| Inventory variants | 140154cd0 generic, 140154f80 generic fixed, 140155220 animal, 140155910 research, 140155ee0 trader, 140155f90 building, 1401573d0 limbs ([limbs window](#limbs-window)) | | Window | container contents; which building opens which: [selected building](#selected-building). An animal's inventory and loot use `Kenshi_InventoryAnimalWindow` (main grid, `backpack_attach`, OPEN BAG, data panel; no equipment slots; Meitou swaps the layout by the shown character, #32); a live animal's inventory or loot window (the player's own, or another faction's not down) has no main grid ([animals](animals.md#death-items)) |
| CharacterTradingWindow / Box | 14072a880 / 14072a070 | Kenshi_CharacterSelectionWindow / Box | Middle | character picker for trade ([economy.md](economy.md#12-slaves-prisoners-animals)) |
| DialogueWindow | 140725740 | Kenshi_ConversationPanel | Middle | portraits, names, dialog line, money ([dialogue](dialogue.md#ui)) |
| DialogueSpeechBubble | 140725f30 | Kenshi_SpeechPanel | Dialog | floating speech ([dialogue](dialogue.md#ui)) |
| ContextMenuGUI | 1407977a0 | Kenshi_ContextMenu | Popup | verbs, see [ui-input.md](ui-input.md#context-menu-verbs) |
| BuildModeWindow | 1404e5210 | Kenshi_BuildWindow | Middle | categories, buildings, stats, Commands box, Confirm / Undo / Build, floor arrows |
| CharacterEditWindow | 1405f4dd0 | Kenshi_CharacterEditor | Back | character editor |
| MessageBox | 1406e70a0 | Kenshi_MessageBox | Info | message, buttons (Return = first, Esc = last) |
| MessageRoller | 140724af0 | Kenshi_MessagePanel | Popup | rolling event messages |
| Tutorial panel / list | 140975ca0 / 140977640 | Kenshi_TutorialPanel / Kenshi_TutorialsWindow | Window | tutorial text |
| OpenSaveFileDialog | 1401a0b10 | Kenshi_OpenSaveFileDialog | Window | file dialog; Meitou uses it for the editor's IMPORT only ([characters](../characters.md#import-and-export)) |
| InteriorModeButtonWindow | 14077a1f0 | Kenshi_InteriorMode | Back / Main / Window (several widgets) | interior mode toggle |

**Observed** (installed `data/gui/layout/Kenshi_AdvancedOptionsWindow.layout`, XML inspection): the layout contains only
Root, Datapanel and TooltipPanel, with no option controls. Loading the layout alone cannot populate the options.
**Observed** (user's original-game screenshot): the bottom panel explains the hovered option; it is not a Reset/Close button area.
**Observed** (installed `locale/en_GB/LC_MESSAGES/main.pot` and the eight non-English catalogs, de/es/fr/ja/ko/pt/ru/zh; no test checks it):
`kenshi/titlescreen.cpp:557..563` each identify a label and a longer description, in hunger/death/damage/production/research/building/nests
order, and all seven have translations. Runtime reads the template and translates the exact message key.

### Splash

**Verified** (decompile of `FUN_140916140`, `FUN_140914850`, `FUN_140913720`): a full-screen `WhiteSkin` widget coloured black, holding one ImageBox per
slide, `Kenshi_Splash_Logos` then `Kenshi_Splash_LoFi` (`lofi.png`, 677 x 700), all hidden at first. A slide's height is the image height x `DAT_1421337ec` (the GUI's horizontal scale = screen width / 1920, the width of `Kenshi_UI.png`; `FUN_1406e3c30` sets it and the vertical scale `DAT_1421337f0` = height / 1080) x a
factor (100 for Logos, 0.7 for LoFi), capped at the screen height; its width keeps the image's aspect; it is centred (integer pixels). Each frame the current
slide is shown with alpha min(1, 3 x seconds since it started); a press (any of four input flags) is remembered; once the slide has been drawn at alpha 1
on more than three frames, a press or more than 4 s ends it: hidden at once (no fade out) and the next starts. The scale is **Verified** (`FUN_1406e3c30`, atlas 1920 x 1080 read from the install); Meitou uses it (`LoadingScreen.SplashSlideHeight`), which differs from height / 1080 only off 16:9.

Meitou plays it in the Faithful mode on a start that opens on the title, over the boot (`LoadingScreen.StartSplash`) when the Interface setting "Splash
screens" (`UserConfig.SplashScreens`) is on its Faithful side (the default is Meitou: no splash), never in the Meitou mode; the loading screen shows if the boot outlasts it. The two slides take
8 s or more, the boot 3 to 4 s (Observed, 2026-10-22): skipped, the title shows that much sooner. Presses skip only once input exists, after the world's boot (engine limit). The Faithful title is opaque, so the boot's view is not warmed
behind it (the original loads a world only for a game; [engine](../engine.md) "Loading").

### Title screen and its windows

**Verified** (decompile 2026-10-22: TitleScreen `FUN_140918ef0`, its update `FUN_140913880`; LoadSaveWindow `FUN_140480100`, LoadGameMenu
`FUN_140480b50`, SaveGameMenu `FUN_140481ed0`, ImportGameMenu `FUN_140481130`; NewGameWindow `FUN_140917530`, refresh `FUN_140916620`), **Observed**
against French 1440-line screenshots. Every caption the code sets is the catalog's message upper-cased (boost::locale to_upper) unless noted.

- **Title buttons**: "Continue", "New game", "Load game", "Import game", "Options", "Credits", "Exit". Each first closes the start, load and import
  windows and the credits (`FUN_140914a90`); Load and Import close their own window when it is open, New game leaves its window as it is. Continue
  loads the save named by `continue=` (`FUN_140914c40`) and shows only when that save's `quick.save` exists ([save.md](../formats/save.md#where-saves-live)); every save request (the Save window, quicksave, and the autosave through `FUN_14047b920`, all kind 1) writes `continue=`, so it names the last save written (**Verified** `FUN_14047c310`, `FUN_14047be70`). Meitou (`UserConfig.ContinueSave`, `FrontendScreens.ContinueSlot`): the folder of each save it writes successfully is kept in `meitou.user.json` (it never writes `settings.cfg`); with none kept yet, the newest save in Meitou's own save folder, else the install's `continue=` name looked up in the original's per-user save folders, then the install's. Version text: the literal "Kenshi 1.0.68 - x64 (Newland)" (Meitou: "Meitou - Faithful UI").
- **Esc menu buttons** (**Verified**, `FUN_1409180e0`; source references `titlescreen.cpp:636..661` in `main.pot`): "New game", "Save game",
  "Load game", "Options", "Exit", "Resume", set over the layout's captions (its "EXIT GAME" never shows). **Observed** (issue #1684 screenshots,
  French): its Exit asks "Are you sure you want to exit?" with Yes / No; Meitou's asks main menu, quit or cancel. Meitou widens the message box
  when a button's caption is wider than its text region (`MessageBoxFit`, both UI modes); captions that fit keep the layout's size. A large
  box (`Confirmation.Large`, Meitou's own warnings) is twice the layout's size in the Faithful UI and 720 wide with bigger text in the Meitou UI.
  Meitou's own buttons (HOST MENU, UNSTUCK, RESTART) take the file's button size and distance, and the panel is as high as the shown buttons
  need (`MultiplayerLayouts.PlaceMenuButtons`, engine choice).
- **Escape on the title** (**Verified**, key handler `FUN_14082b010`, key code 1, when no message box or edit box takes it): `FUN_140914a90` closes the start, load and import windows
  and the save-progress window; only when it closed none of them is the quit flag set (the same flag the Exit button sets, no confirmation). Hiding the credits panel
  (done last in that function) is not counted, so Escape with only the credits showing hides them and quits. Meitou: `PlayerInterface.EscapeKey`, with the title the only open screen; with a window
  open the generic Escape closes it.
- **Deleting a save** (`LoadSaveWindow::keyPressed` `FUN_14047fd00`, **Verified**): Delete or Backspace with a save selected in the load, save or import window (the handler `FUN_14047fd00` is installed by the shared base constructor `FUN_140480100` and tests no window; it fires only while the list has key focus); the save in use gets "Delete Save" / "This save
  file is currently in use and cannot be deleted" (OK); any other a Yes/No "Are you sure you want to delete this save game?" whose yes runs `deleteSelectedSave`. No button. Saving asks "Overwrite save {1}?" only on a byte-exact name match (`FUN_14047d830`, no case folding; **Verified**), so on a case-insensitive file system a differently-cased name saves into the existing folder unasked. Meitou: "in use" is the save the running game was loaded from or last written to (quicksaves and autosaves included).
- **Credits** (`FUN_140914230`, `FUN_140913880`): `data/credits.txt` read once, empty lines dropped, a "-" line a blank one, untranslated, in
  `CreditsPanelContent` (white, "HCenter Top"); the content starts 0.85 of `CreditsPanel`'s height down and moves up 25 px a second of wall-clock
  time, with no loop or stop. Credits again restarts it. `CreditsPanel` is a Widget skinned `Kenshi_EditBox`: its text box covers the panel, not
  the template's Client ([MyGUI](../formats/mygui.md)).
- **Placement**: the start and import windows at 0.5, 0.05 of the screen (0.6, 0.05 for the start window from the in-game menu); the load and save
  windows centred, with the left edge at the screen's centre while the title exists; the advanced options under the start or import window.
  Meitou mode centres all four (start and import together with their options panel).
  Those windows leave the title's buttons live (another button replaces them; Meitou: modal screens that pass clicks through, `MyGuiScreenHost.PassThrough`).
  Esc closes the top window, else the credits (Meitou).
- **Advanced options help**: the last option whose name was under the pointer, kept while the panel is open (Meitou: the name column only, so the
  pointer can reach the help's bar down the right side); a text taller than the panel scrolls with a
  vertical bar (**Observed**).
- **Exit** (`FUN_140914600`, message helper `FUN_140742130`): title "Exit", text "Are you sure you want to exit?", buttons Yes and Cancel, upper-cased;
  the helper translates its captions (Ok, Yes, No, Cancel, Abort) once into statics, and the French game shows "CANCEL" untranslated (**Observed**).
- **Start window**: "Choose your beginning", "Advanced options", "Begin", "Cancel"; the start's name. A DatapanelGUI in `DescriptionPanel`:
  "Difficulty:", "Cash:", "Play Style:" (not upper-cased) with the record's `difficulty`, "c."`money`, `style` as stored (French keeps "Default",
  "RPG"), then `description` as a wrapped line. Rows: pitch 0.94 / max(1, (int)(40 x panel height / screen height)) of the panel, from 0.03 of
  it. The panel is made with the scroll flag (`FUN_140917530` passes 1 to `FUN_14073ffe0`), so its canvas is not the panel's width
  ([text panel lines across](#4-hud-mainbargui)); Meitou puts the label at 3 % of the panel's width and the value right-aligned in 93 %.
  First start "1980-gamedata.base" (Wanderer); the arrows wrap.
  The window's Advanced options keep their values between openings and after a load (**Verified**, [character-stats.md](character-stats.md#new-game-advanced-options-that-change-these-mechanics)).
- **Load, save, import**: title "Load game" / "Save game" / "Import game"; buttons "Load", "Save", "Import", "Cancel"; column headers "Name" (fill)
  and "Date" (180 screen pixels, so 1440-line dates are cut off) and "Reset squad positions", not upper-cased. Rows: every folder holding
  `quick.save`, its name as is; the date is the folder's last write in the user's short date and time with seconds; newest first, names compared
  without case and dates by time (`FUN_14047cdb0`). Nothing is selected on opening and the info box (a DatapanelGUI, not a picture) is empty; a
  selection shows Date, File version ("Ancient" when empty), Faction name, Funds ("c."), Members size, Location, Day, at the DatapanelGUI's default
  row count 55 (`FUN_1406fce20`; the start window sets 40, the advanced options 30). The load window's "Reset squad positions" tick (off) moves the
  player's squads to the saved camera pivot ([save.md](../formats/save.md#reset-squad-positions-fun_14036b370)). The Load button is always live (Meitou's
  Fixes page "Load button", on by default, keeps it off until a readable save is selected).
- **Import** (`FUN_14047bad0`, `FUN_140378a30`): ticks reset squad positions (off), buildings, research, dead NPCs, relations (on), flags 0x1, 0x4,
  0x8, 0x10, 0x20 (0x2 always added); Import is live once a save is selected; Advanced options opens its own options window, filled from the save's
  difficulty block. Importing resets the world as a new game does (no start), restores the clock, money, faction name, town discovery and the player's
  squads (their platoon files copied whole), and, when ticked, the player's buildings and their zones, research, dead and imprisoned uniques and
  faction relations; with the reset tick the squads go to (-43500, 0, -6625). The full rules: [save.md](../formats/save.md#importing-a-game-savemanagerimportgame-fun_140378a30). Meitou: built (`SaveImport`); the Advanced options take the selected save's difficulty when opened or when a row is selected while open.

### New game

**Verified** (decompilation: `FUN_14036cb80` and `FUN_140872e00`, `resetGame` and `newGameWithCharEdit`, names from KenshiLib 1ce4a16; relations, start
towns, discovered towns, research and scatter also **Observed** in the original against Son of a Captain, Nobodies, Holy Nation Citizen, The Freedom Seekers,
Empire Citizen and The Cannibal Hunters). The "Meitou" sentences are engine choices, not claims about the original.

- **Relations**: a new game's relations start from the data's (every faction is made anew, `FUN_1409ef230`); each `faction relations` entry then sets that faction's
  relation with the player, both ways, to its v0.
- **Place**: `force start pos` gives (`start pos X`, `start pos Z`). Otherwise a town is drawn among every placement of every listed `town`
  (so a record placed many times, like Waystation, gives any of them). A list with no placed town gives the message "Cannot find any towns from the
  game start town list.", then, as an empty list does, a draw among the TOWN and VILLAGE placements whose faction is real, not BANDIT and not hostile
  to the player (-30 or below); with none, (-43500, -6625). Meitou stands the squad on a walkable spot near that place.
- **Discovered**: every town of type TOWN in the biome group of the start place.
- **Squad**: a SQUAD_TEMPLATE entry makes a squad; a CHARACTER entry makes v0 characters (0 counts as 1), each at the place plus up to 50 on x
  and z, joining the player's current squad. Nobody made: the Wanderer squad `45550-gamedata.base`. **Observed** (1.0.68, data-only starts): the
  first template's squad is Nameless_0 and every CHARACTER entry's characters join it after the template's members, whatever the list order; each
  further template is a squad of its own, Nameless_1 and on (templates of 3 and 5 then a CHARACTER of 2 gave 3 + 2 and 5; a CHARACTER of 2
  then a template of 3 gave one squad of 3 + 2; templates of 5 and 25 gave 5 and 25). The character editor lists every start character.
- **Research**: the start's `research`, or `5359-gamedata.base` when it lists none.
- **Clock**: day 1 (set by the reset), 10:00.
- **Meitou custom start** (`CustomStart`, the Meitou UI's new-game dialog): the Wanderer start with its squad made of its CHARACTER (the Wanderer squad's
  leader) once per squad member, the chosen cash, optional starting tech level (1 to 6 unlocks all non-blueprint RESEARCH records up to that level), and
  the chosen TOWN as its town list (none: the fallback draw above), or in its place a point picked on the map (`CustomStart.Position`) as its
  `force start pos`. The map takes a point only on open ground (`OpenGround`, engine choice): inside the map less its outermost zone, less than
  `DeepWaterDepth` (15) under the water, and joined to ground 1500 units away by steps no steeper than the coarse route's 40° walkable slope
  (terrain only; rocks and buildings are left to the spawn's walkable search round the point). Each member can carry its own `StartKit`
  (`NewGameStart.MemberKits`, falling back
  to the shared `Kit`): optional playable RACE override, individual stat levels (1-100, falling back to the shared level or roll), armour grade
  quality (armour, crossbow and `PLAYER_WEAPONS` weapon model), primary weapon (hip if <= 7 x 1 and no sidearm, else back), hip sidearm, crossbow (with
  bolts), armour slots (head, shirt, body, legs, boots) and backpack. Each chosen gear item goes into the character's rolled loadout before the look and
  inventory are made, replacing the rolled item of the same section; an item the race may not wear there (its race lists, a slot the race closes) keeps
  the rolled one. **Observed** (headless run, base game: 1 character, c.5,000, Ancient Samurai Helmet and Armour, Large Backpack, Desert Sabre: worn in
  head, armour, backpack_attach and back, the rolled Rag Loincloth kept on legs). In place of a race a member can be an animal (`StartKit.Animal`, any
  named ANIMAL_CHARACTER): it is made of that record instead of the CHARACTER, at its chosen age (`StartKit.AnimalAge`: Pup 0.2, Teen 0.5
  or Adult 1, the default; it grows from there, [animals](animals.md#ageing)) with its record's bag empty, and wears only a backpack, which
  replaces that bag after spawning when it lists the animal's race (an animal wears nothing else, [animals](animals.md#pack-animals)).
  Relations the player sets (`CustomStart.Relations`, -100 to 100 per FACTION) become entries of the start's `faction relations`, replacing the base
  start's entry for that faction, so they apply, make the faction known and steer the fallback town draw like the data's entries do.
  Each member can also carry supplies (`StartKit.Supplies`: ITEM records with quantities, any `item function` but blueprint look templates 11,
  money 14 and severed limbs 17): after spawning (and after an animal's bag) each is added as an auto-add into the inventory (an animal's into its
  bag only); what finds no room drops at the character's feet.
  A person's four limbs (`StartKit.Limbs`) each keep their own, go missing or carry a prosthetic (a LIMB_REPLACEMENT of that limb's `slot` with a
  `material`, which the race may wear): the prosthetic replaces the rolled limb in the loadout and is fitted at the kit's quality as a `robot limbs`
  roll is ([limb replacements](character-stats.md#limb-replacements-and-robots)); a missing limb drops the rolled one and becomes a treated stump after
  spawning, as a `starting health` entry below the part's -HP makes it.
- **The Slaves**: **Observed** (1.0.68 factory/status decompilation): its template's `malnourished` flag gives
  [170 hunger](character-stats.md#hunger-blood-and-parts). CHARACTER `slave` initially sets state 1 and job 187; with no owner assigned, the
  [status update](carry-loot.md#a-slave-far-from-its-owner-escapes) turns it into state 2 and removes the job. Entering a cage gives it the cage's
  owner (`FUN_140330600`); a workmaster gathering it uses `setChainedMode`, which assigns the master and restores job 187.

### Loading screen

**Verified** (decompilation: constructor `FUN_14091a280`, show/hide `FUN_140916ca0`, picture `FUN_1409163e0`, tip `FUN_140913640`, per frame `FUN_1409133d0`):

- The layout is used as it is; nothing is moved or resized but `LoadingText`.
- `LoadingText`: the catalog's "Loading" upper-cased (through the global locale) and left-aligned. It is placed so that the text with two dots is centred
  horizontally in `LoadingPanel`. One dot is added per second of real time, back to none after three. Its font `Kenshi_UI_Messages` (MailartRubberstamp)
  has only the codes A-Z and the dot.
- Tips: every non-empty line of `tips.txt` (resource group General, so a locale's own copy) is kept, with a written `
` read as a line break. Each
  showing puts one at random in `MessageText`, or nothing when there are none. `MessageText` wraps through its template (`Kenshi_GenericTextBox`).
- Picture: each showing takes a random group, `Int(0, n − 1)` with the global `rand`, of the image set `Kenshi_LoadingScreen`
  (`kenshi_images.xml`). The group is set by name and MyGUI resolves a name to its first group. The base data names the `loading_screen9` and
  `loading_screen10` groups `LoadingScreen6`, so vanilla shows `loading_screen1..5` at 1/8 each and `loading_screen6` at 3/8. Pictures 0, 9 and 10
  ship but never show.
- Hiding is immediate, with no fade.
- The bar at the top right is the background loading bar below, not part of this window.
- Meitou (`LoadingScreen`, Faithful mode): as above. `tips.txt` is read as UTF-8, else Windows-1252, since the French, German and Spanish files are
  Windows-1252. With "Mod loading screens" (`UserConfig.ModLoadingScreens`, default on) enabled, Meitou merges the active-locale base `tips.txt` with
  every enabled non-base mod's `tips.txt` in load order (`LoadingScreen.CollectTips`), deduplicating exact lines so mods can add tips without copying
  or overwriting vanilla tips; its Faithful side keeps the single-file resource lookup. The Meitou mode keeps its own panel, spinner, bar and slide-out.
- Meitou mode picture (engine choice): one at random per showing of `loading_screen0.dds` to `loading_screen15.dds` as the resource lookup finds them
  (a mod's file of the same name replaces one). With the Interface setting "Mod loading screens" on its Meitou side (`UserConfig.ModLoadingScreens`,
  the default) every other `loading_screen*.dds` name in the resource folders joins them, once per name, so a data mod adds pictures by shipping
  them under its own names (e.g. `gui/loading_screen_mymod_1.dds`). Its Faithful side keeps only the numbered ones. The Faithful mode is unchanged.
  A mod whose folder holds the file drawn for such a name gets a "Loading screens" switch under its row on the Mods page; off, its pictures are left
  out (`UserConfig.HiddenLoadingScreenMods`, by `mods.cfg` name; `LoadingPictures`).
- Tip box: `MessageText`'s text is inset by its skin's text part (`Kenshi_GenericTextBoxSkin`: `18 14 149 74` of `186 102`), so at 1920 x 1080
  the original's box is 553 x 172 px (**Verified** against `Kenshi_LoadingScreen.layout` and `kenshi_skins.xml`). At 1680 x 1050 it shows the
  longest tip (`tips.txt`, 221 characters) whole, in four centered lines (**Observed** 2026-11-14, 1.0.68 full screen, a mod whose `tips.txt`
  holds only that tip). Meitou mode (engine choice): the tip panel is 480 x 120 at 1080 rows with 16 px
  text, a box of 427 x 76 px that holds three lines; a tip that wraps to more grows the panel upwards, never past the top of the screen
  (**Observed** 2026-11-14: at 1080 rows a 172-character tip takes four lines, at 1440 rows the longest takes five, all shown).

### Background loading bar

**Verified** (decompilation, the resource loader's update `FUN_14044bf40`; **Observed** in a vanilla screenshot, also without RE_Kenshi):

- Widget: a `ProgressBar`, skin `Kenshi_ProgressBarFill`, created once by `createWidgetRealT` at real coordinates (0.9, 0, 0.1, 0.02), align
  Left Top, layer `Top`, no name. So it sits at the top right over the loading screen and over the game alike.
- Counters: each update counts the loader's pending requests (two queues). A rise adds to a total, a fall adds to a done count, and both reset to 0
  when nothing is pending. The bar's range is the total and its position the done count.
- Visibility: the bar shows when the total is above 0 and a wait counter is 0, tested before the counter steps. The counter goes back to 6 when the
  total is 0 and counts down otherwise, so the bar appears after six updates with work pending and hides as soon as the queue empties.
- A second pair of counters over two other queues is kept the same way but not drawn.
- Meitou (`ResourceLoadBar`, Faithful mode): stepped once a drawn frame. Pending means the objects' plus the characters' loads (engine choice: the
  original's queue holds the meshes and textures it loads in the background; terrain and foliage streaming are left out). The characters' part counts only
  the looks the renderer is going to build (the build step's own rule: near the eye or a kept point, or a portrait), not those of far NPCs it leaves
  unbuilt until the eye comes near, which would keep the bar up for the whole session. It is drawn last on the
  loading screen and over the in-game UI.

## 4. HUD (MainBarGUI)

Layer Middle, per-frame update FUN_140728d50 (**Observed**):

### Paused and loading panels

**Verified** (`FUN_14072d3b0`, `FUN_140787d40`, `FUN_1406e9fa0`): `PausedPanel` (`lbPaused`, "PAUSED") shows while the paused byte is set, whether by the
player, a menu or the [loading pause](game-loop.md#loading-pause). `LoadingPanel` (a TextBox; the exe sets the catalog's "Loading..." over the
layout's "Loading ...") shows while a load started by the camera's block runs, held or not. Both are hidden at start. Meitou: `PausedPanel` at
speed 0 and under the loading pause; `LoadingPanel` only with the loading pause switch on, or in a shared game paused by its players, naming them
([replication](../replication.md), "Clock").

### Squad bar

**Verified** (decompiled `FUN_14072d3b0`, `FUN_140415e00`, `FUN_1404131e0`, `FUN_140412ed0`; constant 10 read from the exe):
`SquadPanel`'s layout TabItems ("Squad 1..3") are removed at start (`removeAllItems`); a tab per squad is added at run
time, each page holding an `item_box_v.layout` ItemBox (vertical, fills the page) of `Kenshi_PortraitCharacter` cells. Cell
side = min(int(0.9 × box height), int(0.9 × box width) / n), n = members (at least 1; 10 when more than 9), clamped to 60..128 px
and rounded down to even. Cells fill rows left to right and wrap; the ItemBox scrolls past the last row. Matches the earlier
observation of frames at ~72% of the page at 1080p (the 128 px cap). Meitou scales the px limits by height / 1080 and scrolls one
row per wheel notch.

**Danger pulse** (**Verified**, `FUN_140415410` each HUD frame from `FUN_140415630`; constants read from the exe): each tab button's template
`Kenshi_SquadTabButton` has an `Image` ImageBox (`Kenshi_SquadButtonCombatImage`, 2 px in from each side, hidden at alpha 0). A tab whose page
is not shown (`FUN_140415880` shows only the active squad's page) and whose squad has a member that passes the portrait danger test (flag 2 under
[Portrait cells](#portrait-cells), `FUN_1404123a0`) shows it, its alpha from 0 up by 10 per second to 1, held 0.5 s, down by 1 per second to
0, and again, on unscaled frame time (it pulses while paused). When the test fails or the page is shown it hides at once and the next pulse
starts from 0. Meitou: `SquadTabAlerts`.

### Portrait cells

**Camera** (**Verified** by decompiling the portrait render `FUN_14084b890`). The character sits alone at the origin of a separate scene,
unrotated (it faces +Z), on a skeleton of its own with the live one's bone sizes and a movement scale of 1 (the live body's is the shape's,
[animation](../animation.md)). A humanoid (character vtable slot `+0x250`; an animal stays in the binding pose; Meitou plays an animal's idle)
gets cumulative blending (**Verified**: the call is `Skeleton::setBlendMode(1)`, OgreMain's vtable slot `+0x208`; OgreMain's
`Skeleton::setAnimationState` divides the weights by their sum only in mode 0) and four clips at weight 1, enabled in this order: the
appearance's `idle stance` at time 0 (**Verified**: the routine's disassembly passes 0), `postures` at `Posture`, then the other two with their
sliders exchanged, `shoulder set` at `Neck position` and `neck set` at `Shoulder set` (**Verified** in the disassembly too). The live body
(`FUN_1405338f0` -> `FUN_14052cf80`) pairs them straight ([animation](../animation.md#posture-sliders)), so a portrait's neck and shoulders
sit differently from the character's in the world. Meitou: `CharacterRenderer.AddPortraitPostures`.
The camera has a 25 degree vertical field of view and the atlas's aspect, 1 (`FUN_140845f30`); the cell is the whole view (`rtt.compositor`:
`RTT_Portrait` draws a 128 x 128 G-buffer that the lighting quad resolves into the cell's viewport).
The camera looks at the `Bip01 Head` bone plus the race's `portrait offset x/y/z`. The offset is scaled by the character's
size when it has a race. The eye is `(0, 0, portrait distance)` turned first about X by a pitch, then about Y by a yaw, both from the
character's `portrait serial` `s` (an unsigned int):

- yaw = (s mod 500 / 1000 - 0.25) π, so −45° to +45° about the front;
- pitch = (s mod 252 / 1000 - 0.083) π, about −15° to +30°.

The camera keeps a fixed Y yaw axis.

Nothing fits the picture to the body, so a race with a large `portrait offset z` and a short `portrait distance` (Swamp Turtle 30, Iron Spider and
Crab 35, Gorillo 40, Cage Beast 45, all at distance 10; Beak Thing 21) has its head in the picture for few serials only: the camera turns about a point
far in front of the head. **Observed** (original 1.0.68, a test start with 20 animals): three of three Cage Beasts, one of two Gorillos and one of two
Beak Things have an empty portrait, the other Beak Thing shows a dark dot, five Swamp Turtles a piece of shell or a leg (#4008).

**Where the serial comes from** (**Verified**):
- A new character gets `(int)(random[0,1) × 4e9)` (`FUN_1406223f0`, Character `+0x664`).
- Loading reads GAMESTATE_CHARACTER `portrait_serial` (`CharacterAnimal::vfunc_18`), or takes the handle's serial when the key is missing.
- Saving writes it back (`FUN_1406280a0`).

**Atlas** (**Verified**, the portrait manager's constructor `FUN_140414380` and its cell picker `FUN_140413310`): one texture
`portraits_texture` of 2048 x 2048 with 128 x 128 cells, so 16 x 16 = 256 portraits, each cell taken from a used-flag array of that size.
Meitou: [character-renderer](../character-renderer.md#meitou-stage-and-portraits), "Atlas layout".

So each character keeps one random angle for life. Most come out three-quarter, some nearly frontal; none are profiles. **Observed**:
the user's base-game save atlas shows a near-frontal face. Serials are not unique: **Observed** (2026-11-17, a census of 11 saves read with
`SaveGame`), in a base-game save of 1296 characters 58 share their serial with another (1266 distinct values), while no two characters of any of
the saves share a handle.

**States** (**Verified**, `FUN_140414dc0` sets the flags, `FUN_140415150` applies them to the `Kenshi_PortraitCharacter` cell). The cell has
`BackgroundImage`, `BackImage`, `PortraitImage`, `FrontImage`, `NameText` and the `BorderPanel` button. The image set is
`Kenshi_PortraitImage` in `kenshi_images.xml`.
Meitou draws squad-bar names in front of the frame, inset from its edges, and ellipsizes names wider than the caption.

| Flag | Set when | Shown as |
| --- | --- | --- |
| 1 | the character is selected | the `BorderPanel` button's selected state |
| 2 | the character is ≥ 1000 units from the camera and ≥ ~316 from the camera's focus, and either (a) it is not down (slot 6), the float at its AI `+0xb0` (below) is > 0 and it is not imprisoned, or (b) `+0x279 & 7` (being eaten, [Health word choice](#tooltips)) | `Background` `Hurt` (red) instead of `Normal`, flashing |
| 4 | dead or unconscious (slot 107: `+0x5bc` / `+0x5b9`), carried (`+0x3d4`), or in a bed (`+0x2f8 == 1`) | `PortraitImage` alpha 0.25 (faded); this also stops the flash |
| 8 | in combat mode (`FUN_140436610(c, 1, 1)`, **Verified** disassembly `1404150bc`: a melee fight, or shooting or manning a turret at a target that is up; [Combat mode](#4-hud-mainbargui)) | `BackOverlay` `Combat` |
| 0x80 | hunger (`+0x4b8`) < 1.25 | `BackOverlay` `Hunger`, only when not in combat |
| 0x10 | the inventory holds, in section 9 or 5, an item whose slot 94 answers non-null (`FUN_1405c8a10`). Only `LockedArmour` overrides slot 94. The item loader makes a `LockedArmour` for ARMOUR with `is locked` (`FUN_140580750`). That is, shackles. | `FrontOverlay` `Slave` |
| 0x20 | imprisoned (`+0x2f8 == 2`, cage or restraint) | `FrontOverlay` `Prison` (wins over Slave) |
| 0x40 | `+0x279 & 7` | `FrontOverlay` `Eaten` (wins over both) |

- **Flash** (PortraitData `+0x28`, a direction of ±1). When flag 2 turns on, the direction starts at −1. Each frame the background's alpha
  changes by direction × frame time × 2. At 0 the direction flips to +1, and at 1 it flips back to −1. That is a full 0 → 1 → 0 cycle
  every second. Without flag 2, or with flag 4, the alpha stays at 1.
- The AI `+0xb0` float is SensoryData `+0x88` (slot 13's object), the summed aggression of the sensed characters whose fight targets this one
  ([perception](perception.md), `FUN_140854370`): someone is attacking it. Meitou: `CharacterSnapshot.Threatened` (`SenseBlock.ThreatToMe` > 0,
  one per such attacker). Sections 9 and 5 are the ARMOUR `slot` values of the shackle records (`Prisoner Shackles` 9, `Hive Prisoner Shackles` 5; **Observed**).
- A portrait is re-rendered when its flags change, when its character changes, or when PortraitData `+0x30` / `+0x58` is set.
- A cell wider than 94 px switches `NameText` to a larger font.

Meitou (`PortraitBar`):
- The serial is `CharacterCold.PortraitSerial`. It is read and written as `portrait_serial` (or taken from the handle's serial), and rolled at spawn otherwise.
- "In danger" is taken to mean "in a fight". Being eaten is `MedicalState.EatenCountdown` (the original's counter, set by each bite, one less per medical tick).
- Shackles are worn ARMOUR with `is locked`, which the original makes a `LockedArmour`.
The HUD stats labels (`StatsText`: MARTIAL ARTS ...) are drawn in the painted face, Sentencia at its resized 22 pt, 15.3 px at 1080 p
(**Observed**: glyph shapes and widths in a base-game screenshot; [mygui.md](../formats/mygui.md) for the resize); Meitou uses
`Kenshi_PaintedTextFont_Medium` there. Meitou draws them in the standard face at the HUD size.
JOBS and RANGED start enabled (user-reported original defaults).
HUD text size: `Kenshi_StandardFont_Medium` (the MyGUI default font, `core_settings.xml`) is Exo2 SemiBold 20 pt at 50 dpi, a 13.9 px
em (**Verified**, `kenshi_fonts.xml`). The base game draws HUD text at that size at 1080 p (**Observed**: user screenshots; Meitou's
former 16 px floor came out 10-15 % wider). Meitou uses it as the in-game minimum and for the HUD panel and body-part lines.
HUD text colours (**Observed**, ink sampled from a base-game screenshot): StatsText labels (MARTIAL ARTS ...) are grey ~#69625e,
the `TextColour` `0.4 0.380392 0.356863` (#66615b, also the orders buttons' text) of `Kenshi_TextboxPaintedText`, the template whose font
(`Kenshi_PaintedTextFont_Medium`) they use (**Verified**, `kenshi_templates.xml`); Meitou takes these labels, and the Stats window's attribute
rows, from that template so a UI mod that recolours it applies; the jobs hint is ~#483b30, which is
Secondary at the `JobsPanelInfo` EditBox's `Alpha` 0.5 (**Verified** property, `Kenshi_MainPanel.layout`): MyGUI multiplies a
widget's alpha into its children (`InheritsAlpha`, default true), and the text is drawn by the EditBox template's client.
**Verified** (`Kenshi_MainPanel.layout`): `OrdersChaseButton` is captioned JOBS; Meitou binds it
to Jobs; the saved `chase mode` flag is that switch (**Verified**, [perma-jobs](ai-tasks.md#perma-jobs)). In the original a right click on it does
nothing (**Verified** by hand in the original 1.0.65 with RE_Kenshi: a right click on JOBS with the switch on, and again with it off, left
the button and the jobs list as they were). Meitou's right click turns every job off,
also those that run with JOBS off ([order toggles](../simulation.md#order-toggles)): the button shows tinted red, every row of the jobs list
dims, and the button's tooltip gains a line saying so; both interfaces.

- Shortcut buttons INV, STA, MAP, TEC (research; user-requested caption; installed layout says TCH, **Verified** by reading `Kenshi_MainPanel.layout`), SQD, HLP (its click runs the same toggle as F1, the Tutorials window: FUN_14072d3b0 delegate to FUN_1406e1f20, **Verified** by decompile); floor panel with text "Floor {1,num}"; four speed
  buttons ([game-loop.md](game-loop.md#speed-and-pause): pause, 1x, 2x, 5x; the current speed's button is MyGUI-selected, **Observed**: the Kenshi
  harness's widget listing of the original at 1x shows `TimeSpeedButton2` selected, so `Kenshi_TimeSpeedButton*Skin` draws it lit
  (`normal_checked`), `highlighted_checked` under the pointer and pushed only while held; Meitou: both UIs, `UiPainter.IsSelected`); money / day / time panel (money `c.{1,num}`; the clock text is described in [game-loop.md](game-loop.md#frame-clocks), money in [economy.md](economy.md#units-stacks-and-traders)); squad tab control; medical panel; orders panel;
  information, tooltip, PAUSED, loading and build panels; town / outpost panel; biome name panel with fading text
  ([Biome banner](#biome-banner)).
- Medical panel (the body parts it shows are in [character-stats.md](character-stats.md#hunger-blood-and-parts)): nine `LifeBar1`..`LifeBar9` widgets in the layout but the code looks up `LifeBar10`, giving the
  MyGUI.log warning "Widget with name 'LifeBar10' not found. [Kenshi_MainPanel.layout]" (**Verified**: log line
  and `Kenshi_MainPanel.layout`, which has LifeBar1..9 only). The front skin `Kenshi_HealthPanelTopSkin` (`Kenshi_UI.png` 240,755, 350x325) paints the
  frame over the rows: nine transparent windows at the layout's row places with opaque bars between them, so anything drawn between those places lies
  partly under a painted bar (**Observed**: the texture's alpha, and a 2026-11-18 screenshot of ten squeezed rows whose names were cut by bars at the
  layout's pitch). Meitou: code mods' meters add copies of `LifeBar9` ([modding](../modding.md#registration-surface)). A character with more rows than
  the bars (Blood or Oil, each part, Hunger, meter readings; a race of more parts, none in the base game) shows them a bar's worth at a time on the
  bars (the layout's nine places without meters): the wheel over the panel moves the run a row a step, and `^` / `v` before the top / bottom row's
  arrows mark rows hidden above / below. Life-bar skins in `data/gui/skins` (**Verified**):
  `Kenshi_LifeBarSkin`, `...HurtSkin`, `...HealedSkin`, `...StunnedSkin`, `...CrushedSkin`, `...RobotSkin`,
  `...SplintSkin`; each `LifeBarN` holds the layers `LifeBarNGrey` (Stunned skin), `...Red` (Hurt), `...Yellow` (Healed), `...White` (Splint),
  `...Green` (current), `...Crushed`, `...Robot` (**Verified**, layout).
- DatapanelGUI line types (**Verified**, exe scan 2026-11-04: calls, thunks and vtable words): the plain text-line adder `FUN_1406fdef0` (`DataPanelLine_Text`) and the slider-line adder `FUN_1406fe010` (`DataPanelLine_Slider`) have no caller and no table reference: unused in 1.0.68, nothing to build. The faction-line adder `FUN_1406feb40` (`DataPanelLine_Faction`: faction name, the relation number coloured below `DAT_1416ccd2c` / above `_DAT_141689854`, a centred bar growing left (negative) or right with the relation, and the faction record id in a user string) is called by `FUN_1407f4520` for every other faction of a relation map, which `FUN_1407f4b00` runs for panel type 9 of `Character::fillDataPanel` (`FUN_1405d4260`, the owner's faction `+0x58`; type 5 writes the faction's name line). The type (DatapanelGUI `+0xb0`, passed to the owner's slot 40 by `FUN_1406fa780`) is set by `FUN_1406fd7d0` (vtable `+0xc0`; the only direct caller is `MedicalDatapanel`, type 4) and by the tab button handler `FUN_1406fbd40` (the tab's user int, put there by `FUN_1406fc3a0`, vtable `+0x88`). **Verified** by an instruction scan of the exe for calls through `+0xc0`: the immediates are 1, 3, 5, 6, 7, 0xf (the four inventory windows, `FUN_14014eee0`, `FUN_14014f570`, `FUN_140150570`, `FUN_140151a30`), 0x10 (the HUD bounty text), 0x17 to 0x19, 0x1d, 0x22 (the options and editor panels); none is 9, 0x11, 0x12 or 0x15, and no tab call site passes them as an immediate (the addTab calls with a computed type were not traced). it is not the Overview Faction tab, which uses `Kenshi_FactionRelationsLine` ([Faction tab](#faction-tab)). The key-binding line `DataPanelLine_KeyConfig` is built only by the options builder; the dev actions it lists (`editor_toggle` Shift+F12 level / fog editor, Reload biome data, Rebuild navmesh, editor gizmo move / rotate / scale) have no Meitou counterpart.
- Text panel rows (**Verified**, 2026-12-06): a line's top is `(int)(panel height x (index x spacing + 0.03))` below the panel's, in single
  precision (`FUN_1406f7cb0`, `FUN_1406f9ab0`); spacing is 0.94 / max(1, (int)(count x (panel height / screen
  height))) (`FUN_1406f62a0`, the DatapanelGUI's vtable slot 28). The HUD constructor `FUN_14072d3b0` calls that slot with count 60 for the bounty,
  name and state panels and 55 for the two stats panels (disassembly: the float in `xmm1` at each call). The text is aligned left and top in its
  line. At 1080 lines `StatsText` is 136 px high and holds 6 rows, tops 4, 25, 46, 68, 89 and 110: 21, 21, 22, 21, 21 px apart; `StateText` is 80
  px high, 4 rows, tops 2, 21, 40 and 58. Checked against the original at 1920x1080 (a Grain Silo selected in a paused outpost, then its operator):
  the cap tops of Workers / Efficiency / Max efficiency are at y 943, 964, 985, of the five stats labels at 941, 962, 983, 1005, 1026, of State /
  Goal / Encumbrance / Farming at 836, 855, 874, 892, and Meitou's Faithful interface draws the labels of the three lists on the same rows and in
  the same columns. Meitou: `DatapanelRows` (`HudPanels.PanelRows`; the screen's lines are 1080 x the HUD's interface scale, `PlayerInterface.HudScale`,
  so the Interface scale setting keeps the row count); the Meitou interface draws the same rows in its own text look ([fonts](../formats/mygui.md)), whose glyphs are
  narrower (Max efficiency: 96 px for 101) and whose centred captions can stand a pixel lower.
- Text panel lines across (**Verified**, 2026-12-06): every part is a share of the width W of the DatapanelGUI's canvas, the `PanelEmpty` that
  `FUN_1406fb740` makes inside the panel's `Kenshi_ScrollViewEmpty`, cut to whole pixels. A panel made without the scroll flag (`+0x59`, the
  fourth argument of `FUN_14073ffe0`) gets a canvas the size of the ScrollView, so W is the panel's width: the HUD's bounty, name, state and two
  stats panels (`FUN_14072d3b0`, all 0, disassembly). With the flag the canvas is sized by the other branch, which takes off the VScroll's
  width: the craft queue's ITEMS and two description panels (the three of `FUN_1402bf0f0`) and the start window's (`FUN_140917530`) pass 1.
  A text line (`FUN_1406f9ab0`):
  the label from `(int)(W x 0.03)`, `(int)(W x 0.96)` wide; the value is made at the same left `(int)(W x 0.93)` wide, aligned right (`0xc`),
  then given the label's width and the taller text's height (its `setSize` gets the label's width: disassembly at `1406f9d84`), so a value
  ends at 0.99 of W, not 0.96. A button line (`FUN_1406fa4a0`, `DataPanelLine_Button`): the button from `(int)(W x (0.99 - f))`, `(int)(W x f)`
  wide, f the adder's width clamped to 0..0.98 (`FUN_1406f8390`); the `Kenshi_Button2` adder `FUN_1406ff0d0` passes 1, so a building's
  Dismantle spans 0.01 to 0.99 of W. Down, the button (`FUN_14073fcb0`, a MyGUI Button in the adder's skin) stands from the line's top,
  `(int)(H x l x 1.2)` high: H the panel's height, l the panel's line height, which `FUN_1406f62a0` sets to 0.9 of the spacing (a double step),
  1.2 the button line's +0x14c (`FUN_1406f8390`); so 1.08 of the pitch, taller than a line. A progress line without a label (`FUN_1406fb1b0`): bar and centred text from `(int)(W x 0.02)`,
  `(int)(W x 0.96)` wide. Checked against the original at 1920x1080 (the Grain Silo and its operator above): Dismantle's frame
  x 8 to 228 (a pixel row through it), the Town value's ink ends at x 226, the stats values' at 224 to 225, the operator's State / Goal
  values' at 227, the labels start at 13 and 14; Meitou's Faithful interface draws all of them at the same x. Meitou: `DatapanelRows.Text`,
  `.Button` and `.Progress` for the HUD's text panels (`PanelWideCanvas`) and the code mods' lines under the stats; the other DatapanelGUIs
  keep Meitou's label at 3 % and value right-aligned in 93 % of the panel.
- Text panel lines down after a button (**Verified**, decompile, 2026-12-06): a DatapanelGUI stands its lines on the fixed rows while its flag
  +0x130 is set (clearing the panel, `FUN_1406fd9a0`, sets it). Adding a line whose type (+0x118) is not 0, a text line's (`FUN_1406f7370`), clears
  it (`FUN_1406fd4e0`): a button line is 4 (`FUN_1406f8390`), a progress line 0xb (`FUN_1406f8990`); so does a line whose label is over 1.5 row
  pitches high. That line itself still takes its fixed row; from then on `FUN_1406f7cb0` places each line at the previous line's bottom (slot 11
  `FUN_1406f6ae0`: its widgets' lowest bottom) as a share of the panel's height, which the line cuts back to whole pixels. A button line's
  widgets are its button and its label, which `FUN_1406fa4a0` sizes to the button's height, so its bottom is its top plus the button's height;
  a text line's is its top plus its text's height (`FUN_1406f9ab0` sizes the label to the taller text). **Observed** at 1920x1080 (an
  unfinished Generator II in the player's outpost: Town, Dismantle, PAUSE CONSTRUCTION): Dismantle's frame y 851 to 870, PAUSE CONSTRUCTION's 871
  to 890, 20 px apart where the rows are about 19; Dismantle on a Weapon Smith (Town, Crafting, Dismantle) 870 to 889; Meitou's Faithful
  interface draws the same rows. Meitou: `DatapanelRows.ButtonHeight` and `.Tops` for the DatapanelGUIs' button lines; after a text line
  that follows a button Meitou keeps the fixed rows' step instead of the text's height.
- Switch lines (**Verified**, decompile and `data/gui`, 2026-12-06): `FUN_1406ff190` adds a button line in the template `Kenshi_TickButton2`
  (`kenshi_templates.xml`: root skin `Kenshi_TickButton1Skin`, `Kenshi_StandardFont_Medium`, centred) at width 1, so it spans 0.01 to 0.99 of
  the panel as Dismantle does, captioned with its text. Its only callers (call scan of the exe) are `UseableStuff::getGUIPower`
  (`FUN_140307bf0`), for its Battery and Power lines, each then set to the selected state while `_recievesBatteryPower` (+0x3b4) / `power on`
  (+0x3b5) is set; every other line adder of the panels (the furnace's `Active:`, `Open to public:`, Dismantle) passes `Kenshi_Button2`.
  The skin (`kenshi_skins.xml`, 108 x 26, `Kenshi_UI.png`): a 20 px left column with the light, the rest a dark bar with 4 px borders;
  `normal` the light dark and the caption 0.4 0.38 0.357 (#66615b), `normal_checked` the light lit and the caption 0.69 0.678 0.596
  (#b0ad98), pushed the same piece in both. **Observed** at 1920x1080 (a finished Generator II and a Weapon Smith III in the player's outpost):
  the switches' frames x 8 to 228, a Weapon Smith's Battery y 1003 to 1025 and Power 1026 to 1048, a generator's Power y 1003 to 1025, Meitou's
  Faithful interface draws the generator's Power switch on and off at the same pixels. Meitou: `HudLine.Switched`, drawn by `PlayerInterface.AddLineSwitch`.
- Text panels (**Verified**, decompile of the HUD update and its line-panel class "DatapanelGUI", 2026-10-14): `NameText`, `StateText`, `StatsText`
  and `ExtendedStatsText` are empty widgets in which the code builds a list of lines, each a label and a value aligned right, both from 3 % of the
  width and 96 % wide (see Text panel lines across), in `Kenshi_TextboxStandardText` (Exo2 SemiBold 20, default colour #140806, the palette's Secondary). Colours are
  inline `#rrggbb` from `data/gui/colours/kenshi_colours.xml`: Main #afa68b, Title #492620, Bad #59231a, BadBright #bf4834, Good #a8b774, Alert #000000.
  Every DatapanelGUI line adder (`FUN_1406fe9f0`, which `Character::fillDataPanel` `FUN_1405d4260` calls, and the other thirteen) ends in
  `FUN_1406fd4e0` (**Verified**, call scan of the exe through its jump table, 2026-12-03), so these panels scroll as the crafting ITEMS list does
  ([Craft tab](#craft-tab)): once a line passes the bottom, the ScrollView's vertical bar shows. Meitou (`StatsTextScroll`): `StatsText` only, its
  lines (a character's stats lines then the code mods' lines, or a building's lines then the mods' buttons) one list: while they overflow, the bar
  (20 px at 1080 lines, `Kenshi_ScrollBarV`'s parts) at the panel's right, the rows laid across the rest and cut to the panel; arrows 16 px, a track
  click a page, the thumb, and the wheel over the panel 50 px, at the HUD's interface scale ([ScrollView](../formats/mygui.md#widget-runtime-2026-10-20)).
- Text ink and UI mods: in the base game the text colour of `Kenshi_TextboxStandardText`, `Kenshi_EditBoxStandardText`, `Kenshi_TextboxStandardText_Large`
  and the `SimpleText` part of `Kenshi_GenericTextBoxSkin`, `...FlatSkin` and `...FlatSmallSkin` is #140806, the palette's Secondary (**Verified**, read from
  `data/gui/templates/kenshi_templates.xml` and `skins/kenshi_skins.xml`). The "Palette UI" mods (Dracula, Catppuccin, Tokyo Night, ...) recolour these
  templates and skins together with a dark `Kenshi_UI.png` but leave Secondary unchanged (**Observed**, PR #114). Meitou's code-drawn text therefore takes the
  colour of the template it sits on when that differs from #140806, else the palette's Secondary, so palette-only mods still apply (`MyGuiColours.TemplateInk`).
  The original's panels (`Kenshi_FloatingPanelSkin`) put this dark ink only inside a parchment frame (`Kenshi_GenericTextBoxFlat`) or use painted text, and its
  text straight on a dark surface takes `TextColour` 0.894737 0.860072 0.811019 (the name over `Kenshi_CharacterSelectionBox`'s portrait) (**Verified**, the
  install's `Kenshi_ImportGamePanel`, `Kenshi_LoadGamePanel`, `Kenshi_CharacterSelectionWindow` and `Kenshi_CharacterSelectionBox` layouts). Meitou's own
  Faithful windows and banners write their text on the panel in that ink (`MyGuiColours.PanelInk`).
  - Name: the character's name left and its faction's name right (the player's default faction name is "Nameless"), both Title.
  - State lines: `State:` (**Verified**, `FUN_1405d4260` panel 3, value colour and tooltip): dead `Dead` Bad, "This guy is dead and gone."; imprisoned (`+0x2f8` = 2),
    with `+0x308` clear and the cage's lock found: locked (`FUN_1402aa590`) `Locked (lvl: N)` Bad, "You are locked in a cage.\nThe lock has a difficulty level
    of {1,num}.", else `(Unlocked...)` Good, "The cage you are in is UNLOCKED.\nNobody knows this but you, you can escape any time you want."; imprisoned otherwise: no State
    line; unconscious `Unconscious` (`Rebooting` for a robot race) Bad, "This guy is unconscious and probably needs medical attention and rest."; in a bed (`+0x2f8` = 1)
    `Sleeping`, "Sleeping..."; the ranged controller's line while `Character::isInCombatMode(0, 1)` holds (`FUN_140436610`: controller `+0x36` set and its target not down,
    see "Combat mode"): `FUN_140438640` takes the gun (`FUN_1404345c0`: the character's crossbow's, else the
    turret building's `+0x440` through the controller's building handle) and writes `Aiming...` (reloading flag `+0x80` clear; set only while a reload runs, `FUN_140437ce0`)
    or `Reloading...`, then ` [{loaded}/{shots}]` (gun `+0x20`, `+0x1c`); when the gun's power object (slot `0xc8`) reports none (its slot `0xe8`), `No Power!` in Bad with the
    same suffix replaces it. The row is a progress line (DataPanel type 0xb, `FUN_1406fe170` → `DataPanelLine_Progress` `FUN_1406f8990`, no label: the `State:` key is
    not drawn) filled 0 while aiming and by gun `+0xe0` × 100 of 100 while reloading; no tooltip. Gun `+0xe0` is the reload's done share: every gun class's slot 15
    (`FUN_140446f90`) stores clamp(1 − x, 0, 1) and the reload step passes the time left / the reload time (**Verified**, decompile), so the bar grows. Layout without a
    label (`FUN_1406fb1b0`, **Verified** constants): a `Kenshi_ProgressBarFill` bar from 0.02 of the panel width, 0.96 wide, one row high, and the text over it centred
    at the top (align 8), same box. Meitou (`ProgressLine`): the bar over the line's row with the text centred, from a manned turret's gun (No Power!: a power consumer
    whose machine has no power) else the crossbow (`CombatSystem.RangedLineOf`); defensive `Defensive`, "In defensive combat mode the character will not even try to attack, focusing entirely on defense for a +20 skill bonus."; else
    `Normal` (no tooltip). The weather notice also shows here ([weather](../formats/weather.md), **Observed**). Meitou: all of them;
    `Goal:` the name of the goal the AI chose (AI `+0x1c0`, set by the goal scorer `FUN_14050df10`; read by `FUN_14050f3c0`, **Verified** decompile), not its running plan step, so a sleeper whose goal is 153 reads Going to bed while it lies in bed; else Aimless (Meitou: a fleeing NPC, whatever started the run, shows "Running away", 35's name; else a code mod's job it runs, the name the mod gave it ([modding](../modding.md) "Mod jobs"); else on the operate task the TaskData text of the order or job row it runs, e.g. Training for 97 (**Observed**, the original through the harness: Goal: Training at a Training Dummy MkI), and the same on a lock order's row, e.g. Lockpicking for 76 and Cutting lock for 285, walking to the lock or at it; else when the AI is not running the character, its movement task's name, e.g. Moving, Attacking, else Aimless), tooltip "Current goal of this character."; `Encumbrance:` (int)((1 - f) × 100) "%" with f the encumbrance factor in 0..1, Bad from 50 %.
    Its row tooltip (**Verified**, decompile): Title `Encumbrance:` | Title the percent (Bad from 50 %) and ` (word)`, the burden word as the inventory's (Weightless, Lightweight, then Moderate, Heavy, Overloaded with their own Title tag; dead: Dead);
    `Athletics XP:` and `Strength XP:` as the extended lines; `Run Speed Penalty:` and `Stealth Penalty:` both the percent. Meitou: one leading tag per text (the word takes the percent's colour); the XP rows only where the extended stats are known.
    Then, alive, the "Current Skill" line (**Verified**: decompile of the HUD update `1405d4260` panel 3, 2026-10-26; vanilla screenshot "Labouring 1" while operating a machine):
    `Character +0x198 currentSkillUsing` (KenshiLib 1ce4a16), which the task updates set each tick (constants such as 4, 5, 6, 9, 0xb, or the machine's stat; the shooting
    task `Task_RangedAttack` `FUN_14033bfb0` 35 Crossbows, turret manning `Task_UseTurret` `FUN_1403474f0` 11 Turrets unless the turret is broken, **Verified** decompile) and the HUD
    clears after reading it unless the game is paused (`DAT_1421349c9` = GameWorld `+0x8b9 paused`, KenshiLib 1ce4a16; sole writer `FUN_140787d40`, pause requested or speed 0,
    zeroed by the GameWorld constructor `FUN_140874e70`: **Verified**, writer scan of the disassembly; [game-loop](game-loop.md#speed-and-pause)), so a paused game keeps the
    last line. Meitou: the line holds a skill used in the last tick (`SkillInUseTick`); paused, no tick runs and it stays. With a named stat: label its name from the editor table (`FUN_140888440`, no
    colon), value the effective level `FUN_140884ac0(stat, 0)` as `{1,num=fix,p=0}`. Its tooltip and colour come from `FUN_140890b00` (**Verified**, decompile; the
    `getHealthStatModifier(stat, hunger, wounds, darkness, robotParts, weather, gear)` flags read from the outgoing stack slots, KenshiLib 1ce4a16): `{1} skill:` with the
    trained level (`FUN_140884ac0(stat, 1)`); then each term of the stat multiplier `FUN_1406457e0` asked alone as p = (int)((1 - f) × 100), shown when p > 0 as Bad
    `-p%`: `Injuries:` (wounds), `Hunger:`, `Weather:`, `Working in darkness:`, `Robotics:` (robot parts; p < 0 shows Good `+|p|%`, labelled `Limbs disabled:` when
    `MedicalSystem::hasRobotics` `FUN_140883690` is false); `Armour/equipment:` (gear; not for strength or perception) as
    `FUN_140889320(-p)` (`+n` above 0, else `n`, a sign colour from `FUN_14073fc00`) and `%`; for perception instead, when the armour's summed `perception bonus`
    (the int CharStats `+0x30`, **Verified** disassembly `140891d1a`) is not 0, `Armour/equipment:` `FUN_140889320(bonus)` with no `%` (the effective perception
    `FUN_140884ac0(0x18, 0)` is (trained + bonus) × multiplier); for strength `Missing arm penalty:` -33% (0.66) with either arm disabled; `Total:`
    the effective level truncated. It returns whether the six terms (not the missing arm) sum above 2: the line is Bad then. The `-`/`+` prefixes are the short
    `.rdata` strings `DAT_14168901c` / `DAT_1416ba64c`, `-` and `+` (**Verified**, bytes, Ghidra `B_Bytes`, 2026-10-26).
    **Combat mode** (**Verified**: decompile, call-site disassembly and writer scans, 2026-10-26; names KenshiLib 1ce4a16). `Character::isInCombatMode(melee, ranged)` `FUN_140436610`
    is true with `melee` while CombatClass `+0x130 combatModeActive` is set (only `initCombatMode` `FUN_1406659b0` writes it: on at a melee fight task's start, off at its end,
    [combat](combat.md#fight-lifecycle-and-orders)), or with `ranged` while the ranged controller's `combatMode` (`+0x2f0 → +0x36`) is set and its current target (hand `+0x48`)
    resolves to a character that is not down (slot 6 `FUN_1405c9e10`: dead, unconscious, ragdolled or carried, prone state playing dead or KO). `combatMode` is set by the
    controller's `setup` `FUN_140434570` on every update of `Task_RangedAttack` and of `Task_UseTurret` (not broken) and cleared only by `end` `FUN_140437470` from both tasks' end
    (slot 3) and the constructor; `Task_UseTurret`'s update on a broken turret calls `AITaskSytem::taskImpossible` (`FUN_14050c890`, via `14001953d`), which ends it. Callers here: the portrait's flag 8, the melee branch below and Strength XP pass (1, 1); `getGUIStatsDisplayMode` passes (1, 0).
    `getGUIStatsDisplayMode` `FUN_1408840d0`: the weapon in hand (`getCurrentWeapon` vtable `0x3c0`), else the first item of the back section, else of the hip (`FUN_140747e00` /
    `FUN_140747c30`); none: 1; a crossbow with CharStats `+0x129 rangedMode` set and movement `+0x640 → +0x24 currentlyMoving` clear (written by `CharMovement::update` `14065ffa0`:
    the current speed `+0xb8` above 0.1, on one path above 0, 0 when it stops): 2; else 1 when in melee combat mode with
    CharStats `+0x1f0 currentWeaponType` 5 (fists), else 0. The stats lines below follow it (1 Martial Arts, 2 the crossbow lines, 0 Attack and Defense).
    Meitou (`CombatSystem.IsInCombatMode`, `StatsDisplayMode`): melee combat mode runs from the engagement or the switch from the crossbow to the fight's end or the switch to the
    crossbow (the melee task's boundaries); `combatMode` is `CharacterCold.RangedCombatMode`, set by each shooting tick and cleared at the fight's end or the switch to melee, or
    manning a turret this tick (manning ends on a broken turret); the targets are the fight's and the turret's; down adds `RagdollSystem.IsRagdoll` (Meitou ragdolls a character
    whole while incapacitated and in carry mode while carried); moving is a horizontal speed above 0.1; ranged mode is the Ranged toggle, on for NPCs as in the combat code.
    Otherwise, when the display mode is 2 or `combatMode` is set (no target test), and `getRangedWeapon` (vtable `0x3d0`) gives a crossbow (none: no line from here):
    stat s = Turrets (11) when `lastUsedWeaponCategory` `+0x3d8` is 7 `SKILL_TURRET`, else Crossbows (35); D = the gun's (crossbow `+0x240`) deviation angle at
    0.005 (s + perception), the shot's cone ([combat.md](combat.md) "Shot"). Line `Accuracy Error:` / `{D,p=2} degrees`; tooltip `Weapon Accuracy:` the gun's
    `+0x10` deviation as `0-{p=2} degrees` (the prefix `DAT_1416f3544` is `0-`, **Verified** bytes), `Skill:` s's effective level `{p=0}`, `Resulting Accuracy Deviation:`
    D degrees (both wrapped in `DAT_141f49248`, the Main tag `#afa68b`, see Colour tags). `+0x3d8` is written only by the Character constructor (0) and by the melee branch
    below, from the weapon in hand's `skill category` (Weapon `+0x234`), so s is Turrets only after a melee fight with a WEAPON of skill category 7, which no base-game WEAPON
    has (**Verified**: writer scan; probe of the install's WEAPON records, categories 0-5, 8 and creature ones only), so only a mod reaches it. Meitou keeps it as `CharacterCold.LastWeaponCategory` (display state, not saved: no loader writes it). Else in melee combat mode
    (`FUN_140436610(c, 1, 1)`; `combatMode` is clear here) `+0x3d8` is set from the weapon in hand (the FISTS WEAPON with nothing drawn, category 5) and gives `Heavy:` (3),
    `Katana:` (0), `Hacker:` (4), `Sabre:` (1), `Martial Arts:` (5), `Polearm:` (8), none for the rest, with the raw level and a Damage tooltip; with no label yet, `Stealth:` (`FUN_14088f900`) while sneaking, else `Athletics:` (raw level, CharStats +0x94) when the speed
    (+0x640 → +0xb8) is over 9 units a second (not the XP gate). Swimming (`FUN_1405c7fd0` 3) replaces it with "Swimming" and the swim speed in mph; Lockpicking (37)
    adds an "Imprisoned:" tooltip. Meitou (`World.SkillLine`, `CharacterCold.UseSkill`): the operating, training-dummy, turret manning (any gunner, `TickTurrets`), shooting
    (`TickRanged`), building, first-aid and lockpicking jobs set the skill; the terms are `StatMultiplier.Compute` with one `StatUse` each (Limbs, Hunger, Stun, Light, DamageState, LimbItems with the fighter's gear factors).
    Fallback tooltips (**Verified**, decompile 2026-10-26): weapon class `Damage:` (int) of the blow's four terms (`FUN_1408868b0`). `Stealth:` value `FUN_140889710`(stored,
    s × 100): `v`, `v (d)` Bad, `v (+d)` Good; tooltip `FUN_14088f9a0`: `Stealth skill:`, `Max speed:` lerp(max(0, (s - 0.1) / 0.8), 12, S) mph (S already sneak-capped, so the cap is applied twice; **Verified**, decompile), `XP rate:` CharStats
    `+0x170` (the last sneaking XP amount, `FUN_1408c65a0`) %, `Carrying something:` Bad `-25%` (`DAT_1416f4450`, **Verified** bytes), `Crawling:` Good `+100%` (ends the
    list), else `Encumbrance:` -n %, `Injuries:` (medical `+0xb4` - 1) %, `Armour/equipment:` (CharStats `+0x3c` - 1) %, `Robotics:` the legs' stealth items, signed; `Total:` s × 100.
    `Athletics:` tooltip `FUN_14088e780`: `Athletics Skill:`, `Max possible speed:` the run value, `Leg injury:` (leg factor `FUN_140884970`), `Encumbrance:`, `Armour/equipment:`
    (the float CharStats `+0x18`: above 1 Good `+` (int)((f - 1) × 100) `%`, below 1 Bad `-` (int)((1 - f) × 100) `%`, so `+0%` can show; [character-stats.md](character-stats.md#gear-factors)), `Robotics:` (legs, athletics), `Total speed:` (Main) the top speed. Swimming value: the swim speed `FUN_140885eb0` in mph; tooltip `Skill:`,
    `Max Swim Speed:` (`FUN_140883e30`), then Bad label and value above 1 %: `Injuries` (leg factor × 0.6 per unusable arm), `Hunger`, `Encumbrance`, `Robotics` (the
    four limbs' swimming items, signed), `2 Broken Arms!` (character `+0x5bd` and `+0x5be` both clear; Meitou: neither arm works), Bad `-99%` (`DAT_1416f346c`, **Verified** bytes), `Current Swim Speed:`. Meitou models them all (perception's bonus in `Fighter.PerceptionBonus`, `+0x18` in `Fighter.AthleticsFactor`). Max Swim Speed uses Meitou's `Speed.SwimBase`.
    Extended (when expanded): Athletics XP, Strength XP, Toughness XP, KO point, Run speed, Hunger Rate.
    Extended values (**Verified**, decompile of `FUN_140895350`, 2026-10-14; Meitou: `BodySystem.ExtendedOf`, `BodySystem.ExtendedFor`, `HudPanels.ExtendedLines`):
    Athletics XP `{n}%` = (int)(100 × `FUN_1408c5ec0`): the encumbrance factor, ×1.5 when the current speed is over 80 % of the run value V (the `xp rate athletics` constant is applied elsewhere).
    Strength XP `{n}%` = (int)(100 × `FUN_1408c60c0`), the carrying rate (includes `xp rate strength from walking`); in combat mode (`FUN_140436610(c, 1, 1)`, above) CharStats `+0x184 weaponWeightXPMult` (`calculateWeaponWeightXPMult` `FUN_1408838e0`) instead, or with fists (`+0x1f0 currentWeaponType` 5) 1 − the encumbrance factor (**Verified**, decompile). `+0x184` is computed by `FUN_1408839a0` from the weight of the weapon in hand: `CharStats::setWeapon` `FUN_140897f30` (called by `drawWeapon`, sheathing and dropping) passes Item slot 74 (`+0x120`, for WEAPON and CROSSBOW alike `weight kg` × `weapon inventory weight mult` from the Weapon constructor `FUN_140898830`, which the crossbow's does not change), 0 with none, and `_recalculateStats` its copy `+0x228`; so a drawn crossbow trains by its own weight (`+0x1f0` is then 6) (**Verified**, disassembly). Meitou: `BodySystem.WithCombatMode`, `CombatSystem.HandWeight`.
    Toughness XP `{n}x` (the suffix is the `x` at `0x1416bc008`) = `FUN_1408c5f40` (**Verified**: decompile, and in game on vanilla 1.0.65 in issue #82, 2026-10-25): 1, but 2 with medical `+0x166 leftArmOk` clear, +2 with `+0x165 rightArmOk` clear, +2 while `+0x163 bloodlossTrauma` is set, +2 when `+0xa4 worstDamage` is under 15 (field names KenshiLib 1ce4a16). `worstDamage` is a fraction of at most 1 ([character-stats.md](character-stats.md#hunger-blood-and-parts)), so the last term is always on: a whole character reads `3x`, both arms crippled `6x`, a leg below zero adds nothing. Meitou: the same four terms (`BodySystem.ExtendedOf`).
    KO point = (int)`FUN_140643ae0` (negative HP, [character-stats.md](character-stats.md#hunger-blood-and-parts)). Run speed = the current top speed S (CharStats `+0x17c`, which `FUN_140886460` writes with the sneaking cap inside, [speed](pathfinding.md#speed-and-orders); **Verified**, decompile: `FUN_140888fb0` reads it, as do `Total speed:`, `Full speed bonus:` and the Athletics XP rate, #841) × 0.22369362 (units per second to mph) rounded, `{S} (+{d}) mph` or `(-{d})` where d is S minus V in mph (Bad either way); plain when equal. Meitou adds an Interface setting "Speed units" (`UserConfig.SpeedUnit`, default mph): km/h multiplies by 0.36 instead (mph by
0.22369362); the crossbow tooltip's and turret window's ranges, the crossbow's velocity and wind speeds (`WindUnits`) follow it
(`WeaponUnits`: yards and ft/s with mph, the original's metres and m/s with km/h; km/h for wind). Hunger Rate `{n}%` = (int)(100 × `FUN_1408837a0`), the race's hunger rate × its situation factor.
  - Stats lines (by `getGUIStatsDisplayMode`, Combat mode above): Martial Arts (1); Crossbows, Precision, Perception (2); else Attack and Defense; then Strength,
    Dexterity, Toughness and (not in mode 2) Dodge. A value is the effective number, then its change in brackets: `{1} ({2})` all Bad when lower,
    `{1} (+{2})` all Good when higher, plain when equal. The code passes the labels in mixed case ("Martial Arts:").
  - Stat tooltips (**Verified**: strings, row order and branches in the decompile of `FUN_140892120` (stats), `FUN_140895350` (extended), `FUN_140890b00`, `FUN_14088e780`,
    `FUN_14088a2b0`; field meanings **Observed**; Meitou: `HudTips`, `HudPanels.RunTip`). Each line gets a row tooltip (type 1; KO point a text one). Colour tags: Bad `#59231a`,
    Good `#a8b774`, Main `#afa68b`; a signed number (`FUN_140889320`) is `+N` Good, `-N` Bad, `0` in `#140806`; a multiplier (`FUN_1408894f0`) `{x.xx}x`, above 1 Bad, below 1 Good.
    - Breakdown (`FUN_140890b00`, for Strength, Dexterity, Crossbows, Precision as "Careful Shooting", Perception): `{name} skill:` stored value; then, each only when
      n = (int)((1 − f) × 100) > 0 with f the stat multiplier `FUN_1406457e0` with one flag set, `Injuries:` (limbs), `Hunger:`, `Weather:` (dust), `Working in darkness:` (light),
      each Bad `-n%`; `Robotics:` (limb items) Bad `-n%`, or for n < 0 Good `+|n|%` labelled `Limbs disabled:` when no limb slot holds an item (`FUN_140883690`); for strength
      `Missing arm penalty:` Bad `-33%` (int of (1 − 0.66) × 100) when either arm is disabled, for the other stats but perception `Armour/equipment:` signed −n `%` (gear flag)
      when n ≠ 0, for perception the signed CharStats `+0x30` bonus when not 0 (Meitou has no perception gear bonus: no row); `Total:` the effective value.
    - Martial Arts: `Total equipment bonuses:` signed int CharStats `+0x2c`; `Indoors bonus:` `+8` in any building (location type not 0xb, on a roof too) else `-`; `Weather penalty:` signed −(int)(dust × 10) or `-`;
      `Encumbrance penalty:` signed (int)−(0.8 (1 − e) × skill); `Strength XP:` (int)((1 − e) × 100)`%` (the label is the exe's); `Damage:` (int) the fists' damage (`FUN_1408868b0`).
      Value (int)(lerp(e, 0.2, 1) × (bonus + skill)), change bonus + the encumbrance term, bonus = `+0x2c` (+ the weapon indoors field `+0x28` indoors) − dust (`FUN_140884580`).
    - Attack: `Total equipment bonuses:` signed `+0x20`; `Weapon indoors penalty:` signed `+0x28` (the weapon's `indoors mod`) indoors else `-`; `Weather penalty:`; `Base hit chance:` the value `%`.
      Value (int)((bonus + skill) × age), change the bonus (`FUN_1408844c0`, `FUN_140884e80`). **Verified** (disassembly of `FUN_140884e80`,
      `FUN_140884e00`, `FUN_140884f50`): Attack (`+0x120`), Martial Arts (`+0x10c`), and Defense (`+0x124`) all read the raw stored skill with no
      `FUN_1406457e0` injury/hunger multiplier. Indoors (`+0x28` added to the bonus, a positive bonus first dropped under a negative modifier) is location type not 0xb, vfunc `0x1e0` false and the building's `+0xc2` clear (Meitou: in a building's indoor volume, `SightMap.Inside`). An animal (`Character::isAnimal` vfunc `0x248`) shows `Age:` first, its age word ([animals](animals.md#ageing)) with a
      `Stat Multiplier:` `{age:0.00}x` row (slot 0x398), then Attack in place of Martial Arts, with the fighting values × the age, and no Defense. Strength, Dexterity and Toughness show the stat × the age too, Dodge the raw stat (**Observed**, original: an Iron Spider with Strength 40 and Dodge 4 at age 0.5 shows 20 and 4; a Bonedog at 0.5, a Pack Beast at 1.0 and a Garru pup at 0.18 alike). Dexterity also takes the gear's factor as for a person ([animals](animals.md#pack-animals), the observed naked bonus). Defense: `Total equipment bonuses:` signed `+0x24`; `Defensive combat mode:` Good `+20` in defensive mode; `Weapon indoors penalty:` (in any building);
      the row "Your defense skill is your chance of blocking enemy attacks."; value bonus (+ `+0x28` indoors) + skill + 20 in defensive mode, change bonus (+20).
    - Strength: `Strength XP rate:` `{n}%`; `Max carry weight:` (int)(effective strength + `encumbrance base`) with a `%` (the exe's format); `Blunt weapon damage:` (int)
      `FUN_140883c60`; the breakdown. Dexterity: `Attack speed:` / `Block speed:` `{x.xx}x` (CharStats `+0x188` / `+0x18c`), `Weapon cutting damage:` `{x.xx}` (`FUN_140883ba0`);
      the breakdown. Toughness (value plain): `Toughness XP rate:` `{n}x`, `Health KO point:`, `Wound degeneration speed:` `{x.xx}x`, `Damage resistance:` `{n}%`.
    - Dodge: d the dodge stat; `Dodge skill:` signed round(d); `Encumbrance penalty:` round(−(1 − clamp(e, 0.4, 1)) d); `Leg injury penalty:` round(−(1 − clamp(leg, 0.5, 1)) d)
      (leg factor `FUN_140884970`); `Equipment penalty:` round(d × dodge mult − d); `Defensive mode:` `+20` in defensive mode; `-End total:` the sum, which adds the 20 only with
      fists (CharStats `+0x1f0 currentWeaponType` 5, KenshiLib 1ce4a16). Value (int) of the sum, change round(sum − d).
    - Athletics XP: `Encumbrance penalty:` Bad `-{(1 − e) × 100}%` (also at 0); `Full speed bonus:` Good `+50%` above 0.8 V; "This is the rate at which your athletics skill is
      increasing while running." Strength XP: in combat mode `Weapon weight:` (or with fists `Encumbrance:`) the value's percentage; else `Encumbrance bonus:` the rate's percentage, halved while carrying; `Carrying somebody:` Good `200%` while carrying (Character
      `+0x388` not NULL_ITEM, which also doubles the rate); "This is the rate at which your strength is increasing." Toughness XP: `Crippled left arm:` Good `+1x`,
      `Crippled right arm:` `+2x`, `Blood loss trauma:` `+2x`, `Critical wounds:` `+2x` only while `worstDamage` is below 0 (the value's term is always on); "This is the rate at
      which your toughness increases when you get hurt."
    - Run speed (`FUN_14088e780`): `Athletics Skill:` the stored stat; `Max possible speed:` (int) V mph; `Leg injury:` / `Encumbrance:` Bad `-n%` when n > 0; `Armour/equipment:`
      `+n%` / `-n%` from CharStats `+0x18`; `Robotics:` signed (fitted legs' athletics factor − 1) `%`; `Total speed:` (Main key) (int) S mph. Then sneaking `Stealth mode:` Bad
      `max: N`, N = (int)(lerp(12, S, max((s − 40) / 60, 0)) × 0.2237) with s the stealth term (`FUN_140884850`, 0..1), so N is always (int)(12 × 0.2237) = 2; and `Total:` the
      line's text. The line's bracket is Bad for both signs (`FUN_140888fb0`). Meitou: in the panel's speed unit.
    - Hunger Rate (`FUN_14088a2b0`): `Racial hunger rate:`, `Age:` when the age (slot 0x398) is not 1, as the size factor (slot 0x390, lerp(age, `scale min`, `scale max`)), `Encumbrance effect:` 1 + (1 − e) `encumbrance hunger rate` (always,
      though in a bed the rate uses the bed factor), `Resting/KO state:` `bed hunger rate` in a bed or KO or dead, then (independent of the resting row) `Idle:` 0.80x while `CharBody::amIdle` (the rate's 0.8) is set, else
      `Current work:` CharStats `+0x178 currentOperatingMachineHungerRate` when not 1 (**Verified**, decompile). Meitou: `Current work:` with the rate of the machine or seat in use
      (`ExtendedStats.WorkHungerRate`), else `Idle:` while `CharacterCold.AmIdle` (`ExtendedStats.Idle`). `amIdle` is not refreshed while the character is down
      ([character-stats](character-stats.md#free-food)), so one knocked out while idle shows `Resting/KO state:` and `Idle:` both, one knocked out
      in a fight or at work `Resting/KO state:` alone.
  - `HealthText` words in priority: Dead, BEING EATEN ALIVE!!, Dying, Unconscious (N) (N = (int) of the medical float `+0xa0`, the KO timer, taken
    only while it is &gt; 0; "Rebooting" for skeletons; `FUN_14088a8f0`), Recovery coma, Playing dead..., Blood loss KO, Bleeding out,
    Crippled, Crippled arm, Critical, Limb trauma, Staying low, Starving (hunger &lt; 1), Bleeding, disguise words; else by the overall health h:
    Hungry (h ≥ 0.7 and hunger &lt; 2), Wounded (h &lt; 0.7), Slightly Injured (h &lt; 0.9), Normal. h is medical `+0xa4 worstDamage` (**Verified**: `FUN_14088a8f0` tests it against 0.7 and 0.9), the worst part's
    fraction ([character-stats.md](character-stats.md#hunger-blood-and-parts); a leg at 77 % and "Slightly Injured" in a screenshot, **Observed**).
- Side-panel rendering follows the [main UI font policy](../formats/mygui.md),
  with 20-pixel row spacing at 1080 lines for name, state, XP and combat stats. Extended
  labels use the same uppercase Main colour as combat stats (**Observed** in the
  supplied original screenshot).
- Medical rows (**Verified**, decompile): Blood (Oil for skeletons) first, then the body parts, Hunger last; each `LifeBarNDatapanel` gets the name centred
  and an arrow string right-aligned in Alert; the number goes in `LifeBarNValue`. Layers are sized as width fractions from the left (Grey is a full-width
  background). Part (H flesh +0x40, S stun +0x44, D bandage +0x48, R rig +0x4c, Mx maximum; **Verified** `FUN_14088a8f0`): Green (H − S)/Mx, Yellow
  (H + D − S)/Mx, Red (Mx − S)/Mx, White clamp(green + R × 0.01, 0, 1) with the unclamped green (drawn past the green only), number floor(H − S + 0.1).
  The row setter (`FUN_140721a70`, its arguments read from the call's disassembly at `14088c075`..`14088c0e1`, **Verified**) also takes a robot flag and the limb state
  (`MedicalSystem::getLimbState`: 0 original, 1 stump, 2 replaced, 3 crushed): `Robot` is shown at the green's width when the race is robotic or the limb state is 2;
  `Crushed` is shown at full width when the state is 1 or 3; a stump's White is 0. The Blood row passes RACE `is robot` (race `+0x7c`) as its robot flag and limb state 0
  (**Verified**: disassembly of the call at `14088aada`..`14088abc5`), so a robot race's row (label "Oil") shows `Kenshi_LifeBarRobotSkin` (grey-brown, about RGB 112,107,102 in
  `Kenshi_UI.png`) over the olive green (`Kenshi_LifeBarSkin`, about 126,121,81).
  Arrows, first match: destroyed (H + D − S ≤ −Mx) `!!!   `; H + D < 0: not vital and not robotic `<<   `, vital and below the KO point `<<!!   `
  (none at or above it), robotic non-vital none; H + D ≥ 0 with Mx − H − D > 20 (not a robotic non-vital part) `<   `; else none. The rig is in none
  of these tests, only in the white layer. Blood:
  green blood / capacity, number floor(blood + 0.1), arrows a run of `<`, ceil(|bleed rate| / 0.05) of them (at most 100); `FUN_14088a8f0` (`14088a9ff`..`14088aac5`, **Verified** disassembly) reads medical `+0x78` without testing `dead` (`+0x164`), and neither `Character::die` (`FUN_1407a6200`) nor `FUN_140652000` clears `+0x78`, so dead bodies keep showing their final bleeding arrows while `Character::periodicUpdate` (`1405d03e5`) stops their medical/blood-pool updates. Hunger (0..3): number
  (int)(hunger × 100), Green hunger − 2, Yellow hunger − 1, Red hunger; arrows, first match: `>   ` stomach (+0x64) > 0 (digesting), `<!   `
  hunger < 2, none in a bed (character `inSomething` +0x2f8 = IN_BED), else `<   `. A `<<!!   ` branch for hunger < 1 sits after the < 2 test
  and is unreachable. The row is skipped for robot races (race +0x7c, KenshiLib 1ce4a16, Observed); Meitou still shows it when a robot race's
  `hunger rate` (after modifiers) is above 0, since its hunger ticks and drains normally. The parts come in the
  medical part array's order ([part order](character-stats.md#part-order), **Verified**): head, torso, arms, legs, left before right.
- Information panel: `ExtendingPanel` starts collapsed, its bottom moved onto the panel's bottom (behind the Overlapped `StatsPanel`), and slides over
  0.5 s to its layout place when `ExtendedStatsButton` is pressed (**Verified**). Meitou fix (Fixes page `Information panel stays open`, on by default;
  `UserConfig.KeepInfoPanel`): it starts as last left, the state kept in the config at each press. `BountyPanel` shows only for one selected character
  (`MainBarGUI` `FUN_1407211b0`, **Verified**) that is Diplomatic Status, has a bounty (`FUN_140853740` 1 or more), a slave state, leads a war campaign, has a pending crime
  (`+0x148`), the escaped flag or the bare kidnap victim flag (`+0xe9`, carried or not). The check (MainBarGUI vtable slot 13) first hides the
  panel unless the HUD's focus hand (`0x1421345d0`) is of type 1, a character, so a focused building hides it (**Verified**, disassembly of
  `FUN_1407211b0`); it runs when the focus changes (slot 11 hides the panel, then calls it) and on bounty and crime changes. Meitou:
  `TooltipRuntime.ShowsBountyPanel`, `PlayerInterface.ShowsBountyPanel`.
- Status rows (`FUN_1405d4260`, **Observed**; Meitou puts the slave rows ahead of the bounty rows): a character in slave state 1 / 2 / 3
  gets a title and a text, with `{1}` the owner's name ("someone" without one; the owner faction object's name `+0x1a8`, which the
  [faction rename](#faction-tab) writes, else the owner character's; Meitou: `World.ShownFactionName`):
  "Slave" - "A slave belonging to {1}. Not considered a person with rights, a slave works for his master until death and nothing more. {2}"; "Escaped slave" - "A slave of {1} that has been seen
  escaping. Needs to lay low for a day and avoid getting spotted. {2}"; "Ex-slave" - "Was once a slave of {1} but has now escaped. The heat has died down but he still needs to avoid getting found out. {2}".
  `{2}` is empty for a character with no squad (`+0x250`), else the hint: for state 1 "Your character will have a permanent job assigned called [Obedient slave]. While this is active he will
  automatically work for his master. You can remove this job, but beware of the consequences...", for 2 and 3 "Keep your [Looks Like A Slave] level as low as possible, wear clothing or disguises and
  find a plastic surgeon to restore your hair. Don't get spotted." (3: "... You should be safe if you stay out of towns."). For state 2 and 3 (any character) the same tooltip first adds three rows, each label in Main after a `-` (`DAT_14168901c`): "Situation:" ("Undiscovered"
  in Good when the status `+0x110` is 0 or less, else "Seen!" upper-cased in Bad), "Looks like a slave:" (Main, the float `+0xf4` x 100 through `{1,num}%`) and "Time remaining:" (Main,
  `{1,num} hour` / `{1,num} hours` of `FUN_140598b10`: int(12.0 - elapsed) for state 2, int(96.0 - elapsed) for state 3, else 0, elapsed the game hours since the status `+0x8`
  stamp, [lie low](carry-loot.md#escaped-slaves-lie-low); constants `DAT_1416adc00` 12.0 and `DAT_1416efde0` 96.0 **Verified** by reading the 1.0.68 `kenshi_x64.exe`, sha256 `a596ab4e407c…`);
  then the bounty rows and the text. Meitou: `TooltipRuntime.LieLowRows`, `FixtureRegistry.SlaveHoursLeft`. The free-person text ("You are a free person.", "You are no slave.",
  "The faction that owns you.") belongs to the player's disguise tooltip.
- Status entry (section 0x10 of the same builder, **Observed** by decompile), first match: the leader of its campaign (`Character::isLeadingAWarCampaign` `FUN_1409c4b10`, [game-loop](game-loop.md#the-character-update-budget):
  its platoon's effective leader and the campaign's, so the stand-in for a downed leader; `MissionFormation.CampaignLedBy`) "War Leader" ("This is the Commander in charge of an entire army.") when `CampaignData::_isHostile` (+0x12, KenshiLib 1ce4a16), else "Leader" ("This is the leader of this group.");
  kidnapped (Character slot 0x350) "Kidnapped" ("This character has been kidnapped, law enforcers will try to help"); `isDiplomaticStatus` `FUN_140796240` "Diplomatic Status" ("This is a special
  person with diplomatic importance. Anyone who attacks this guy will be in serious trouble with his faction."; `isDiplomaticStatus(factorInBiome)`, **Verified** by disassembly: the
  character's NPC type (state broadcast `+0x1a0` -> `+0xdc`, KenshiLib `NPCType`) is 5 OT_DIPLOMAT (the CHARACTER `NPC class`), and with the flag also
  `FactionWarMgr::isBiomeHomeTerritory` for the biome at its position; this entry passes 0, as do four of the other five callers); then for slave state 0: a pending crime (Character `+0x148` code, `+0x180` timer) "Committing Crime!" with int(timer), text
  "This character is currently committing {1}, make sure nobody witnesses it." while timer <= 3, else "...has been caught committing {1}! He might end up with a bounty on his head if he
  can't vanish." plus " Current bounty is c.{2,num}" with the local faction's bounty (`getActualBounty`) above 0; the escaped flag (`+0xe8`) "Escaped Prisoner", text "... Leave town to
  clear this status. Expires in {1}" with `{1,num} hr(s)` of the constant 99999 (text only: no timer clears the flag, leaving every town does, [locks](locks.md)); a bounty: the bounty entry; else the slave states above. Crime, escaped and slave entries list the bounty rows
  (`FUN_1405d1400`) before their text; the Leader, War Leader, Kidnapped and Diplomatic Status entries write only their text, so a wanted leader
  or diplomat shows no bounty in the panel (**Verified**, decompile of `FUN_1405d4260`: those branches call neither `FUN_1405d1400` nor `FUN_1405d2da0`).
  "Imprisoned:" belongs to the Lockpicking section. Meitou: `World.StatusOf`, `PlayerInterface.StatusLine` / `StatusRows` / `SlaveRows` (slave hints for
  player characters only; engine choice); the entry's title is the `BountyText` line; Diplomatic Status is `CharacterCold.NpcClass` Diplomat.
- Bounty panel (`FUN_1405d2da0`, **Observed**; colour strings **Verified**: their static initialisers `FUN_14158a2a0` `#afa68b` Main, `FUN_14158a320` `#492620` Title,
  `FUN_14158a460` `#444444` Greyed). The *local faction* (`FUN_140852010` asked with no faction, **Verified**): the booking key ([economy 11.2](economy.md#112-how-a-bounty-is-gained)) of
  the cage's owner at `+0x300` while imprisoned (`+0x2f8 == 2`) and the cage resolves, else of the faction of the status object's `+0x88`; the null key ([economy 11.1](economy.md#111-ledger))
  outside a town or when that faction books none, so a null-key bounty counts as local there. Meitou: `CrimeSystem.LocalKey` (`KeyOf` with no faction; the status town, `StandingTown`).
  - `BountyText`: `Bounty:` in Title and the local bounty in Main; not wanted locally, both Greyed with the *largest* bounty (`FUN_140853740` takes the max, not the sum).
  - **Engine** (multiplayer NPCs, both HUDs). A paid amount is struck through and labelled Claimed. A status keeps its label and shows the struck amount
    if the value column is free. The tooltip marks each paid faction separately using [the inspection overlay](../replication.md), even for a leader or diplomat.
  - Tooltip (attached to `BountyPanel` in `FUN_14072d3b0`), rows per faction, none for the null key (**Verified**, the loop skips a null key): name and `c.{1,num}` (Main for the local one, else Greyed); `-Wanted For: ` and the first
    four crimes joined by `, `, a row keyed `" "` with the rest (untagged for the local faction, Greyed otherwise). Then, imprisoned: "Imprisoned, sentence time:" `FOREVER`
    (length >= 2000), "Imprisoned, sentence time remaining:" ceil(length - elapsed) `{1,num} hr(s)` (both values Title), or "Imprisoned" / "Waiting to be released";
    otherwise a `-------------------------` row and "This character is wanted by the authorities. Turn them in for a reward." with, after a line break, `FUN_1405d1110`:
    "The bounty will expire in {1,num} hr(s)" (int(0.04 × amount − elapsed), Main), "Notorious: The bounty will never expire." (amount > 9999, Title) or "This character
    is not wanted by the local faction" (Main). Meitou puts the expiry on a row of its own (an inline tag only leads a row) and, in the Meitou UI, under each faction's rows (none for a prisoner, as the original: its hours left run below zero in a cage, where the lifetime's sweep is skipped, [economy 11.3](economy.md#113-lifetime); #1064).
  - Meitou UI: the native inspector's bounty/status badge shows the same rows as its tooltip (`TooltipRuntime.BountyPanelRows`, shared with the classic `BountyPanel`),
    so the factions that placed a bounty are listed on hover there too (#2164).
- Inspecting another faction's character (**Observed** in the original, not traced in the code): a left click on a character that is not yours fills the information and medical panels with that character (name, faction, state, stats, extended stats, medical rows). Meitou keeps this as display state, `PlayerState.Inspected` set by `InspectCommand` (not hashed, not saved); your selection is kept (Meitou: someone is always selected, `PlayerState.Prune` picks the first living character of yours when every selected one is gone or dead); a click on your own character or the ground clears the inspection. In multiplayer a character of the viewer's own faction in a squad left to other players (`SquadView.Controllers` without the viewer) is inspected the same way, as the server lets the viewer neither select nor order it (`PlayerInterface.MaySelect`).
- Money panel: `MoneyLabelText` is set to "Money" (without the layout's colon; 25 % opacity when the amount would overlap it), `DayText` "Day: {1,num}", `TimeText` HH:MM (**Verified**). A "1x"
  seen next to the clock in a player's screenshot is not written by the vanilla code (**Observed**; most likely a mod).
- Squad tabs: one per player squad with members, captioned with the squad's name unchanged (**Verified**); the first player squad reads `Nameless_0`,
  its platoon's name (the faction's name and its platoon counter; **Observed**). Tab width min(header width / tabs, ButtonWidth × UI scale), in the skin's
  `HeaderPlace`, whose 37 px height also scales: the tabs are about 49 px tall at 1440 lines (**Observed**, owner screenshots 2026-11-07,
  same save in both games; the caption font matched). Meitou: the HUD's `TemplateScale` is height / 1080. The bar shows the active squad (`FUN_1407f5520`: a cached platoon at player interface +0x2a8, else the selection's, else the faction's
  first; **Observed**); a tab makes its squad active. The tab refresh (`FUN_140416140`, **Verified**) rebuilds the row from the squads with members and a valid
  platoon link only, so an empty squad has no tab even when active; first, when the active squad has no members, the first squad in order with members becomes
  active (none with members: it stays, no tab is checked). Meitou: `SquadManagement.KeepActive`, each slow tick; selecting a character of another squad makes its squad active (engine reading of the cache).
  Editing squads: [Squads tab](#squads-tab).
- `FloorPanel` stays as laid out and `FloorText` is "Floor {1,num}" of the viewed floor each frame; `BuildPanel` is always shown (**Verified** /
  **Observed**).
- Orders panel (FUN_14072b540): buttons Block, Hold, Chase (`OrdersChaseButton`), Passive, Jobs, Ranged, Taunt,
  Sneak, run-speed arrows (`SpeedArrowLeft/Right`, see below), Medic, Rescue, Prospect, a behaviour slider (captions AGRESSIVE / CONFIDENT / SUBMISSIVE,
  **Verified** in `Kenshi_MainPanel.layout`; its frame is invisible and disabled and the exe never names `BehaviorSlider`: dead layout, **Verified** by byte search) and a jobs list ([ai.md](ai.md#packages-and-goals)) with the hint "To add jobs, hold shift key when
  giving an order". Jobs list (`JobsPanel`, an ItemBox of class `OrdersItemBox`): "assigned player jobs and
  orders for the selected character"; each row has an X that removes the job, top rows take priority and rows can be dragged to reorder (tutorial strings,
  **Verified** in the exe). While a row is dragged, the ItemBox draws its cell again under the pointer on its drag layer, keeping where it was taken, and the row
  stays in the list (MyGUI `ItemBox::updateDropItems`; the cell's update `FUN_140723ee0` sets only the text and the alpha, so the copy looks like
  the row; **Verified**). Meitou: `OrdersPanel.AddJobDrag`. Its rows are the job list alone (`+0x88`, count `+0x90`, through `FUN_1405c8f30` / `FUN_1405c8f10`, **Verified** `FUN_1407263b0`): neither the order
  queue nor the second list is shown. Empty, `JobsPanelInfo` shows "[No jobs assigned]" and the hint. Rows (**Verified**, `FUN_14072b540`, `FUN_1407263b0`,
  `FUN_140724cb0`, `FUN_140729d50`, `FUN_140723ee0`): an `OrderCellView` of `Kenshi_OrdersPanelOrder.layout` (300 × 20: a `Kenshi_ConnectBarSkin` bar,
  `OrderText` `Kenshi_TextboxStandardText` 10 px in and 35 px short of the right, `RemoveButton` `Kenshi_Button1` 30 px wide at the right, red "X"), int(24 ×
  height / 1080) tall and the box's width less 4 × width / 1920, less the bar's when the rows overflow; text `#afa68b` + (index + 1) + ": " + the
  TaskData's name (+0x138), then ": " + the target's name when TaskData +8 is set and the target resolves; alpha 0.5 when the jobs switch is off and the
  type does not run without it (`FUN_14050c1c0`). **Observed** (owner screenshot 2026-11-07): machine rows read "3: Operating machine" with no
  building, so for them the suffix is empty or the target does not resolve. A follow row names its character: "1: Staying close:
  Kashyk" on the player's dog (**Observed** in the original, 2026-11-14). Meitou keeps the building (a town's well or farm too, #1039), rock (#969), training dummy or character after the number and lays
  each row from the layout, dragged to reorder. Hold = hold position; Block = defensive mode (CharStats +0x128, read by the block chance, defence and dodge; the buttons' standing orders: [combat.md](combat.md#fight-lifecycle-and-orders)) (+20 melee defence, no attacks; **Verified**
  against the tooltip string in the exe: "gain 20 to his melee defense skill ... will not attempt to make any
  attacks"); Passive = non-combat mode (tooltip strings; all the orders panel's tooltips: [Tooltips](#tooltips)).
- Speed selector: the `SpeedPanel` ImageBox shows an image of `Kenshi_CharacterSpeedSet` / `Icons`, indexed Walk, Jog, Run, Group;
  the index is the movement mode ([pathfinding.md](pathfinding.md) "Speed"). Each arrow steps it by -1 / +1 with wrap over all four,
  plays `General_Click` and applies the mode to every selected character; a refresh shows the lead's mode. Right after the panel is
  built the index is 0 (Walk) until the first refresh. **Verified**: `kenshi_images.xml`, the panel's name list in FUN_14072b540 (exe bytes
  `Run`/`Jog`/`Walk`), arrows FUN_140722580 / FUN_140722630, apply FUN_140722500, refresh FUN_140726930. While any selected
  character's posture (+0xe0, vfunc 0x368 = FUN_1405c7e10) is 1, `PS_STAYING_LOW`, the arrows do not step (FUN_1407f3a20, **Verified**): the displayed (lead's) mode is
  applied to everyone, the low uncrippled ones standing up instead ([ragdolls](ragdolls.md#staying-low)). Meitou: `RunSpeedCommand` in `Orders`.

### Town panel

`TownPanel` of `Kenshi_MainPanel` (bottom right; class `TownPanel`, MainBarGUI +0x128, KenshiLib 1ce4a16). **Verified** by code unless noted:
- **Widgets** (constructor `FUN_140724e10`): `OutpostNameEditBox`, `OpenToPublicCheckBox`, the `Research` / `Power` / `Battery` `ProgressBar`s (range 100) with their
  `...Caption` boxes; the labels get `Open to public:`, `Research:`, `Power:`, `Battery charge:` through the translator.
- **Shown** (HUD update `FUN_140728d50`): while the town list `DAT_142134100` has a town (and a global `DAT_142133ae0`), the shown town stays while the
  GameWorld +0x580 position (the camera focus object, same address as `DAT_142134690` of [corpses](character-stats.md#corpses); a `PlayerInterface`, **Verified** by address and constructor) is within its radius (`vfunc 0x2a0`, X/Z); else the nearest town (`FUN_140927e40`, X/Z) of the player's
  faction or with byte +0x3d0 set, kept only if the position is within its radius. No town: hidden.
- **Town change** (`FUN_140722de0`): the name box gets the town's name, the tick its +0x380; both are enabled only for a town whose faction is the player's (+0x250).
- **Each frame** (`FUN_140727380`): Research = the research manager's current research (+0x58) name and its progress x 100, else `None` and 0. Power = the town's +0x474 /
  +0x47c x 100 (+0x47c <= 0: 100 when +0x474 > 0, else 0), caption `{1,num}/{2,num}` of (int)+0x474, (int)+0x47c. Battery = +0x48c / +0x490 x 100, caption (int)+0x48c /
  (int)+0x490, then ` >>` when +0x488 > 0, else `<< ` before it when +0x484 > 0 (exe strings). Field meanings: [Power](buildings-production.md#power).
- **Actions**: the tick flips Town +0x380 and plays `General_Click` (`FUN_140721e50`); the name box's accept sets the town's name (`FUN_140722d60`), no other check. +0x380 is
  the town state's saved `public` ([outposts](../formats/save.md#player-outposts)) and makes the town a trader destination and stay ([ai](ai.md#package-classes)).
- Meitou (`TownPanel`): the subtree is registered as a screen panel (drawn under the windows, not raised, skipped by Esc and Tab) so the box takes typing; the
  position is the camera pivot; the towns are the player's outposts (`WorldSnapshot.Outposts`) and, for the +0x3d0 flag a purchase sets, the level towns
  holding a building the player owns (`WorldSnapshot.OwnedTowns`, negative `Number`, name box and tick disabled) and, in multiplayer (engine choice:
the original has no other player's outposts), the other factions' outposts where the player's faction holds a house, owned or rented
(`TownLookup.HeldOutposts`, the gates' rule; looked for once a game second; in `OwnedTowns` with their own number, name box and tick disabled); Enter or losing the focus renames
  (`RenameTown`; an empty name is ignored, engine choice; the handler drops control characters and cuts at 2048, what the box's MyGUI default lets
  through: `OutpostNameEditBox` in `Kenshi_MainPanel.layout` sets no `MaxTextLength`, **Verified** against the layout); the tick sends `SetTownPublic`; both only for the player's own outposts
  (`PlayerTown.Public`, saved as `public`), and a placed town of the player's faction through its twin
  ([player-faction towns](factions-squads-towns.md#player-faction-towns)). A public outpost is a wandering trader's destination as a public placed town is, and keeps it for its stay.
  The Interface scale setting places the panel by `TownPanel.PanelRect` ([settings](../formats/settings.md)).
  Code mods' lines (engine extension, [modding](../modding.md#registration-surface)) go below Battery charge, the panel growing upward by a row each (its lower edge stays; its own rows move up with its top).

### Biome banner

**Verified** (`MainBarGUI::vfunc_10` `140728d50`, the HUD's per-frame update; save `FUN_140728af0` / `FUN_140728c10`) unless noted. `BiomeTextPanel` (full width, 0.24 to 0.36 of the screen height, hidden in the layout)
holds `BiomeTextBox` (`Kenshi_BannerTextFont`, centred, shadowed) between `BiomeNameTopLine` and `BiomeNameBottomLine`.
- **Region.** The BIOME_GROUP of the area sector (64 x 64, `(c + 147465) / 4608` per axis, `FUN_1408f56b0`) under the camera pivot (`DAT_142133310 + 0x58`, `CameraClass::center`, KenshiLib 1ce4a16, **Observed**). A group named `NONE` (bytes at `1416c4bf4`) or with id `18003-gamedata.base` never shows.
- **Track.** While the LoadingWindow is up (`FUN_1406e2100`) the stored group is only set to the one under the pivot (a load announces nothing). Else, each frame with dt the real frame time (`DAT_142133790`, [game-loop](game-loop.md#frame-clocks)): `hold -= dt`, `cooldown -= dt`.
- **Show.** The group differs from the stored one, `cooldown <= 0` and `*(DAT_1421337c0 + 0x128)` is null: that is the MainBarGUI's TownPanel, whose first qword is the town it currently shows (`FUN_140722de0`:21-22), evaluated after the panel update in the same frame (`FUN_140728d50`:284-321) (**Verified**): the text is the group's record name, `hold = 5`, `cooldown = 30`, the panel appears at alpha 0 and `New_Biome` is posted
  ([audio](../audio.md#interface)). The code also stores 480 when the group is the one shown before, then overwrites it (**Observed** dead store). Lines: the panel grows to the text height `ceil(0.65 h)` + 4 line heights; the top line
  starts at the text's left, the bottom one ends at its right (both centred when the text is narrower than the lines).
- **Fade.** Visible: alpha + 2 dt up to 1 while `hold > 0`; once `hold <= 0` alpha - dt, hidden below 0. On hiding the game stores the group and the time and tests its `arrival dialog` (`FUN_1408015d0` -> `triggerAreaArrivalDialogue`: squad banter, [dialogue](dialogue.md#arrival-banter)).
- The stored group (`+0x1d8`) follows the pivot's every frame unless the `+0x128` test blocks it, so a region crossed during the cooldown is never announced.
- **Save.** CAMERA `biome_text_timer` = the cooldown, `biome_text_groud` = the stored group's string id (empty: none), set back on load. `area` (`FUN_140375360`) = the name of the group under the pivot, empty for `NONE`.

Meitou (`BiomeBanner`, both UI modes): the group comes from the weather region under the pivot; the layout's own line positions (**engine choice**: the text-size layout above is not reproduced); the block is the town panel showing a town (read a frame late: the poll runs before the panel sync); a new world or a load only takes the group under the pivot (a load keeps the saved cooldown, clamped at 0 on save where the original writes its raw falling value).

### Messages

**Verified** (`MessageRoller`, constructor `140724af0`, update `140724310`, show-next `140723590`) unless noted. Event messages ("Discovered {1}"...) show one at a time in
`Kenshi_MessagePanel.layout` (Popup layer; `Kenshi_MessageSkin`, a three-part paper strip, 0.359 x 0.065 of the screen; `MessageTextBox` centred, word-wrapped,
`Kenshi_StandardFont_Large` in ink `#140806`), queued. A message whose text is already queued or showing is not queued again (add `140724530`,
which compares each queued string and the shown caption). Its caller's flag false clears the queue and the shown message first; of the 107 call sites
(`r8b` before the call in `kenshi_x64.exe`) 95 pass true, the caught-stealing one `14070f7e0` among them, 11 false, 1 a variable. Its top-left is the
absolute position of the HUD's `MessagePanel` (`14072d3b0`; lower centre, 0.32 / 0.71 of the screen), of the build window's `MessagePanel` while that is open (`1404e5210`). Each message shows at alpha 1 for 4 s, then a MyGUI alpha fade to 0 at coef 3 (⅓ s); its end shows
the next (**Observed**: the delegate's body is not read). Nothing new comes up while the LoadingWindow is up. When an unknown widget (`DAT_1421337d0 + 0x38`) is visible the panel
sits above another one instead.

Meitou (`MessageRoller`, both UI modes): its own notices (Saved, Loaded, errors) share the queue, errors in `Bad` red; always at the HUD's spot; real-time timers; no notice clears the queue.
A world that replaces the one shown (a load, an import, a new game, the main menu, a server, a replay) empties the queue and hides the message shown, as the original's `GameWorld::resetGame` (`14036cb80`, which calls the panel's `1407244d0`, **Verified**)
does on a load, an import and a new game; only a server's announcements stay, which come with the chat.
A sale or purchase posts no message (**Verified**: neither 1.0.68's `kenshi_x64.exe` nor its interface catalog `locale/en_GB/LC_MESSAGES/main.pot`
holds a "sold"/"bought" line; their only "for c." text is the building purchase prompt).

### Dialogue log

The Overview's Messages tab ("DIALOGUE") is the `MessagesTextBox` EditBox (`ManagementScreen+0x148`, unlimited length). **Observed** (KenshiLib 1ce4a16
`ManagementScreen::addMessage(owner, message, MessageLogColor)`, 1.0.68 `14049a270`): each call appends a colour tag, then `owner` + `": "` + `message` (owner empty:
`"["` + `message`; separators **Verified** as bytes in the exe), and a line end. Colours: ML_NORMAL (0) `#000000`, ML_PLAYER (1) the MyGUI colour `DialogueTextOption`
(default 0.7 grey), ML_SYSTEM (2) `#c6ac6a` (the first two are strings at `+0x288`/`+0x260` set by the window's setup `14049f5b0`, which
also finds `MessagesTextBox`). The tag replaces the `Kenshi_EditBoxStandardText` ink (`0.078 0.031 0.024`). Callers: every speech-bubble line as it is said (`14067fd80`; the speaker's name, ML_PLAYER when the speaker is a player
character, test `FUN_1407916d0`), the conversation window's NPC line (`140674170`, ML_NORMAL), the player's chosen reply (`140683df0`, the player character's name or
"Player", ML_PLAYER) and each MessageRoller message (`140724a20`, empty owner, ML_SYSTEM).

**Verified** (harness, 1.0.65, a town fight: the tab scrolled to its top, new lines arrived, the view was back on the newest line): new lines move the
visible Dialogue tab to the newest one, wherever the player had scrolled. **Observed** (Steam 1.0.68 `14049a130` and MyGUI 3.2.2 `EditBox::setCaption`): the
visible tab refreshes when new lines arrive, and replacing the caption moves the cursor to the end of the text and scrolls it into view.

Meitou: `World.Said` from `DialogueSystem` (bubble lines, conversation lines, replies) → `DialogueLog.LogMessage`, each line tagged with its colour (ML_NORMAL is
the kit's Main colour in the Meitou mode, for its dark panel); notices log as ML_SYSTEM without the `[`. The newest 200 lines are kept; not saved.
The Faithful UI's tab scrolls to the newest line when it shows an updated log, as the original; manual scrolling holds its position between updates.
The Meitou UI's tab (`OverviewDialogueTab`), like its chat history, follows the newest line only while scrolled to the end; scrolled back, the lines in view
stay put, also when the oldest are dropped (`LogScrollFollow`).

### Inline colour tags

MyGUI 3.2's TextView (its source; **Observed**, no test): in any text widget `#rrggbb` colours the text after it and `##` prints one `#`. Meitou (`MyGuiTextTags`, drawn by
`UiPainter` and in the Meitou UI by `MeitouControlPainter`, measured without the tags): the same for every caption but a box being edited; a tag keeps the widget's alpha; a `#` before anything else stays as written (MyGUI
reads any six characters; engine choice).

### Prospecting

**Verified** unless noted. `OrdersProspectButton` (`FUN_140721800`): with the window visible it hides it; else the selected character nearest the camera pivot (`FUN_1407f4ba0`, **Observed** over the selection) that has no task 150 gets one (`FUN_1405d20d0`,
not through the order dispatcher: no `Right_Click`) and `Prospect_Click` is posted. The key action `prospect` is unbound by default ([ui-input](ui-input.md)).
- **Task** `Task_Prospecting` 150 ([ai-tasks](ai-tasks.md)): the character stands, plays `medic`, progress += its update time until 1.0 (one game second; bar text "Prospecting"); not while swimming; no XP.
- **Result** (`FUN_14048e9e0`): at 1.0 the window gets the spot, the prospector's science (`CharStats +0xe0`, raw) and name. `FUN_14049f180` shows `Kenshi_ProspectingWindow` centred, titled "Prospecting Results", posts `Prospect_Results`, and
  `FUN_14049d850` fills it. With s = science / 100:
  - `OverviewDatapanel1`: `Zone:` the group's name; `Altitude:` `{n} m`, the ground height at the spot (**Observed**, `FUN_1409b32f0`); `Prospector Skill:` the science as an int; `Area Size:` `int((s x 6000 + 2000) x 0.2) m`.
  - `OverviewDatapanel2`: `Wind Speed:` `{x.x} mph`, the current wind speed x 0.22369362 of the spot's weather region (`FUN_140785f50`: the spot's group, the same lookup as `Zone:`, its weather region at
    +0x98, that region's weather instance's `windSpeed` +0x18; 0 without a group or region; layouts KenshiLib 1ce4a16, **Observed**;
    Meitou follows the Speed units setting: km/h x 0.36, `WindUnits.Prospect`), read once when the window fills: `FUN_14049d850`'s only caller is the show `FUN_14049f180`, a row click (`FUN_14049d4d0`) only redraws the map; `Environment:` the group's resources record `green`, `arid`, `swamp` (map keys 1, 2, 3, **Observed**) as `Green 40%`, `Arid 10%`... for those above 0 in `#afa68b`, the first on the label's line, `Dead` when none is.
  - `ResourcesList`: a `Kenshi_ProspectingWindowResourceLine` per resource in the order Water (5), Fertility (6), Stone (2), Iron (1), Copper (3); Carbon (4) is not listed. Caption the name, `ValueText` `int(100 x v)` with v = `uses_resources`
    ([buildings-production](buildings-production.md#resources)) at the spot, coloured `#a8b774` above 0.75, `#59231a` below 0.5, else `#140806`. The rows are radio `CheckboxButton`s, the first checked.
  - `Map` (`FUN_14049d850` sets it up, `FUN_14049cd60` draws it; constants from the disassembly): an image `int(s x 246 + 6)` pixels a side over the square of half-size `s x 6000 + 2000` units round the spot, rows from -Z, each pixel
    sampled at its cell's centre with the resources record of the spot's group (looked up once, `FUN_140a12ff0` reads the record it is passed). Ground: grey `(h - 500) / 9500 x 255` for terrain height h above 500, else black. Water, Fertility, Stone: where h >= 0 and `uses_resources` v > 0.01 (capped at 1), with a = (1 - v) v and g the
    grey, red `(1 - a) g + 255 a`, green `(1 - v²) g + 255 v²`, blue g (bytes B, G, R of `PF_R8G8B8` / `PF_A8R8G8B8`). Iron, Copper: each rock of the resource within 0.6 x the side of the spot paints its pixel (and the three to
    +X/+Z when the image is over 40 wide) red 255 a, green 255 v², blue the grey there, v its own yield (`vfunc_92`) clamped to 0..1. Redrawn for the checked row. `CameraMarker` (`FUN_14048c970`, every frame while the window shows, from `FUN_1406ea070`, and at the fill): centred
    on the position (`Node::getPosition`) of the camera's centre node, the pivot it orbits (`DAT_142133310` is the `CameraClass`, +0x58 `center`), mapped through the map square to the image's pixels;
    turned (`RotatingSkin::setAngle`) by the angle between `NEGATIVE_UNIT_Z` and the camera's facing (`FUN_1406ae860` on the player interface's camera +0x30: centre minus the camera's node position, y zeroed,
    normalised), negative when the facing's x is below 0. **Verified** (disassembly); the class and field names KenshiLib 1ce4a16 (**Observed**).
- The close button hides the window; hiding frees the rows (`FUN_14048d780`).

Meitou: `ProspectOrder` makes `CharacterTask.Prospect` ([simulation](../simulation.md#prospecting)); the window is the faithful screen `prospect` in both UI modes; the report carries the wind and the map, the marker follows the camera's pivot and heading every frame. The results window opens on the seat that ordered the prospecting.

### Selected building

How a building gets selected: [ui-input](ui-input.md#building-picking-and-selection). **Observed** (decompile) unless noted.

- **HUD panels.** The text panels are DatapanelGUIs bound to the focus object (`FUN_1406e91e0`), so a selected building (a house: its first
  door) fills the panels a character would. Each panel has a section number (HUD constructor `FUN_14072d3b0`, panel slot 24): `NameText`
  ("Name") 5, `StateText` ("Info") 3, `StatsText` ("Stats 1") 6, `ExtendedStatsText` ("Stats 2") 7, `MedicalPanel` 0x10. A panel
  asks the object's slot 40 for its section (`FUN_1406fa7f0`). Building slot 40 (`FUN_140301840`) answers:
  - 5: slot 113 (`FUN_1402fdea0`): the building's name left; right the owner faction's name, the player's faction always, another
    faction only when the building's town (`FUN_1400f6c20`) is explored (slot 0x340) and not `is secret` (+0x111, set from the TOWN record by
    `FUN_140931090`, the TownBase constructor that Town, Nest and TownNull run), else empty (**Verified** decompile). Town and Nest share the
    explored slot (`FUN_140951220`). A camp piece's town is the nest (or the town) that stood it up: the camp placer `FUN_140930120` passes it as
    the building factory's town (`FUN_14057cc70` argument 4, **Verified**). Meitou (`BuildingSync.OwnerName`, `PlayerInterface.OwnerName`): level
    buildings (owner `PopulationData.LevelOwnerOf`) and their pieces, furniture fixtures, beds and seats (their town site), camp pieces (their
    nest's knowledge in `PlayerState.Camps`, or their town's); a town machine opened by Loot (a `townwork:` site) shows the same name bar as a left
    click on it, not the player's.
  - 3: `Type:` the record's name when it differs from the building's name, `Town:` the town's name, then the upgrade lines (slot 116, generic
    `FUN_140303030`, **Verified**): with an upgrade target ([upgrades](buildings-production.md#upgrades)) a full-row button `[UPGRADE]` (Good:
    colour tag + "[" + the uppercased translation of "Upgrade" + "]"), whose tooltip is a list of pairs `Upgrades To:` target name, a row per
    material still owed (the target's required less the current state's delivered, > 0: six spaces + item name, `+` amount) and, for a building
    with power, `Power` with the `power output` change (Good, Bad when negative); without a target the line is removed (`FUN_1406fd460`). With a
    downgrade target while the construction state is not complete, `[DOWNGRADE]` (Main) with the tooltip `Downgrade To:` name. WallBuilding's
    slot 116 (`FUN_1402ff760`) has only the upgrade, keyed `Upgradeable to:`, its tooltip without Power; the materials owed are against slot 69's
    state (an attached piece's is its wall's) and the button acts on the piece's wall (its parent handle), else on itself. Then the construction buttons (slot 117 `FUN_1402fea10`, shown when slot 79 `FUN_14029c380` is
    true, **Observed**: the owner is the player's faction and `isFoliage` (+0xc0, KenshiLib 1ce4a16) is clear; then true when the building it is furniture of (slot `0x438`) is
    the player's; else false only for a building with no such parent (slot `0x1d8` handle of type 11) whose town (slot 15) exists, is not the player's and whose record has
    `creates player town`): a full-row button `Dismantle` (caption BadBright) and, while the construction state is not complete, `PAUSE CONSTRUCTION` (Main), captioned
    `[PAUSED]` (#777777) while paused. Dismantle is slot 84 (`FUN_14054db30`, `General_Click`): "You cannot delete this building while it has mounted
    buildings."; items in an inventory: "There are still items in the inventory, they will be lost.\nAre you sure you want to destroy this building?" (a
    research building with items refuses: "You cannot delete this building while there are still items in its inventory.\nPrecious research artifacts and
    stuff, don't lose them."); furniture: "Dismantling this building will destroy all furniture.\nDo you want to continue?"; else the message box
    "Dismantle" / "Are you sure?". Yes (`LAB_14002b666`: a jump to slot 86 `Building::confirmDismantle` `FUN_14054fea0`, answer 2; **Observed**): the interior object's buildings are destroyed
    (`FUN_14054f4d0(+0x1f0, 1)`, by its string `_destroyAllInternalBuildings`), then slot 73 (`addDismantleProgress`) with `FLT_MAX`, so it is dismantled at once with the [refund](buildings-production.md#work-distance); then
    slot 25, each building of `FUN_14054b9d0`'s list is destroyed ("Building::confirmDismantle"), the selection is cleared if it held it, and the town update `FUN_14054d080` runs. Pause is slot 85 (`FUN_140546f40`): flips
    the paused byte, `General_Click`.
  - 3 of a crafting bench (CraftingBuilding slot 40 `FUN_1402ff070`, **Verified** decompile; the colour tags are `DAT_141f49248` + 0x28 k, see Colour tags):
    no `Type:`; `Town:` unless the town is NO_TOWN (the town list's `noTown`); then `Crafting:` (label Title) with the name of the bench's current
    item record (+0x448, which the bench's update `FUN_1402b5680` sets to the queue front's record while the bench is complete and its queue not
    empty, whatever its status or operator) in Main, no count, quality or progress; with none, `Nothing Queued` (Main) with the tooltip "Nothing has been
    ordered for crafting."; then slots 116 and 117 as above. Its section 0xe is the same line as a progress line (`FUN_1406ff780`, green), filled
    by that item's progress (0 with none). For a weapon that record is the WEAPON type, so the line reads the type without its model (`Crafting: Flesh Cleaver`;
    see [Craft tab](#craft-tab), crafted names). Meitou (`ProductionWindows.CraftingLine`): the line after `Town:`, the queue front's item name (`CraftView.FrontName`).
  - 6: `Open to public:` (label Main) coloured `Public` (Good) / `Private` (Bad) for another faction's building; for the player's own building (owner
    +0x250 set) with an interior object (+0x1f0, **Verified** `FUN_140301840`; `FUN_140551b20` creates it only when the BUILDING's `interior` list is
    non-empty, so wind generators and benches get no line) a `Kenshi_Button2` toggle of width 0.3 (Public in Good, Private in BadBright; slot 83 `FUN_140546ef0` flips the byte +0xc8 read by slot
    82, `General_Click`). `For sale:` with a button `c.{1,num}` (both Good) when slot 88 (`FUN_14029c500`) is true: a building of class 0xb with no
    parent whose interior (+0x1f0) has its +0x2c byte clear and type 1, 2 or 3, owned by a faction neither the player's nor
    hostile to it (relation owner to player <= -30, `FUN_1406b26d0`, **Verified**: allied and neutral owners sell), and the bool `sell home` of the
    SQUAD_TEMPLATE the building carries (+0xf0, [whose](factions-squads-towns.md#whose-template-a-home-carries)) set; a building carrying none is for sale (**Verified**, `FUN_14029c500`; no level or saved building state has a `sell home` key). Price (`FUN_1407ad300`): int(f × target × the owner FACTION's float
    `building cost mult` × 400), f = 0.375 when slot 102 (+0x330) answers true, else 1. That slot reads the destroyed byte +0x1a1
    ([construction state](buildings-production.md#construction-state), **Verified** there against `FUN_1405595a0`). The button (slot 80
    `FUN_1407ad410`) asks "Do you want to buy this building for c.{1,num}?".
    Yes (slot 81 `FUN_1407ad6c0`, answer 2; **Observed** decompile): `General_Click`; without the money "Can't afford to buy this building. It costs
    c.{1,num}" (the money test of the player faction's money object also takes it: the callback deducts it nowhere else); else, in order:
    the owner faction's platoons (active and unloaded lists) whose home is the building (`FUN_1406ba570`) lose it (home hand set to null, type 11); the building goes to the player's faction
    (vfunc 0xa0, between the factions' building lists); its owner-platoon hand (+0xd0, whose flags the trespass test reads, [trespassing](economy.md#112-how-a-bounty-is-gained)) becomes
    null; each door (+0x1c0) goes to the player's faction and `FUN_140297040` runs on its lock; each furniture piece of the interior
    holding an occupant (slot 0x300) lets it out (`FUN_14032e2f0`, `FUN_140330600`); the interior's furniture and item groups are destroyed
    (every `BuildingItemGroup` of +0x128 goes, and a group going destroys the item
    it still holds, `FUN_14054a600`; the residents' nest pieces standing on it are interior objects too, [nest debris](../formats/zones.md#nest-debris-and-loot)); the interior's list +0x88 goes to the player's faction; the building's town (one made for it when it has
    none) is flagged (+0x3d0) and drops the nest spots that name the building (`FUN_140928ee0`, list +0x500, added by `FUN_140929340`); when one went,
    the town's instanced debris meshes whose X/Z lies within the building's bounding-box radius (`Ogre::Aabb::getRadius`) of its position are removed
    (`FUN_1408146f0`); a call on interior +0x30 with 0; each evicted platoon gets a new home (`FUN_14099e6e0`): a random
    building of its town that passes slot 88 (for sale, above) and a test of the platoon against it (`FUN_140621230`), found
    through `FUN_1409fc2e0` with BuildingFunction bit mask 0x13 (BF_ANY, MINE, REFINERY: read as the worker finder's 0x41a, so the house
    function 19 is not among them, and no evicted squad ever gets one); its members are ordered GO_HOMEBUILDING (19) on the new home, or with no home found PATROL (22) and the platoon's
    +0x115 (`persistent`) set to 0 (`FUN_1407ebdd0`), each order with the clear flag (**Verified**, disassembly; [order givers](ai-tasks.md#order-givers)); `FUN_14038a720` and `FUN_1404d2dd0` with the building;
    "Building purchased!". Meitou: [house purchases](../simulation.md#town-house-purchases).
  - Meitou's addition, not in the original, in the Meitou UI only (the Faithful UI neither shows the buttons nor applies the levels): a complete
    storage of the player's gets `Put priority:` and `Take priority:` buttons (width 0.4)
    naming its [storage priority](../modding.md) level (Forbidden in BadBright, above Normal in Good); a click raises the level, a right-click
    or Shift+click lowers it, each wrapping (`General_Click`; `SetStoragePriority`).
  - Meitou's addition, not in the original: a building the player built and owns gets a `Rename` button (Main) after Dismantle. It opens the message box
    titled RENAME with a text box (at most 40 characters) holding the building's name; RENAME sends `RenameSite`, Cancel or Esc changes nothing.
    The name, trimmed and without control characters, replaces the record's name in the panel title, the context menu and inventory titles and
    the job list (`Hauling to: <name>`); an empty one gives back the record's name. Saved as [`meitou custom name`](../formats/save.md).
  - Meitou's addition, not in the original, both UI styles: a complete production building or storage (a machine with an inventory or an operator,
    not a turret) of the player's gets an `Access:` button (width 0.3), Public in Good, Private in BadBright; a click flips it (`General_Click`;
    `SetSitePublicUse`). Another faction's public one shows the line as a caption ([public use](../simulation.md#public-use)).
  - 4 is the medical panel's section (**Observed**: `MedicalDatapanel`'s constructor `FUN_140726a70` passes 4 to `FUN_1406fd7d0`; it finds the
    `LifeBarN` widgets and their `Value`, `Yellow`, `Green`, `White`, `Datapanel`, `Tooltip`, `Robot`, `Crushed` and `Red` children, and `HealthText`). The
    header word is slot 114 (`FUN_1402fe040`: Normal / Broken / Under construction with a tooltip); the rows slot 115 (`FUN_140302380`): `Condition`, or
    `Building Condition` when the building has doors (+0x1c0), the number int(progress) and the bar progress / target capped at 1 (`FUN_140547200`; the
    construction state at Building+0x160, [construction state](buildings-production.md#construction-state)), tooltip "The building is under construction
    and at {1,num}% completion." (fraction × 100) while not complete, else "The building is in good condition." at 1 or "The building is damaged.";
    then, while not complete, a row per material: its item's name, `{1,num}/{2,num}` delivered / required (as ints), the bar delivered / required, tooltip
    "All necessary materials are ready." or, in Title, "{1} more 'Building Materials' will be needed to complete this construction." with the
    missing amount (the number in Title, the rest in the default ink). A row's tooltip is set on its `LifeBarNTooltip` (`FUN_1407228a0`, the type 0
    setter). 7 gives nothing for buildings.
    Layers of a building's rows (**Verified**: disassembly of the row adder `FUN_140729f90` and of each call to it and to `FUN_140727250`,
    1.0.68 Steam; the row object's fields +0x18 / +0x20 / +0x28 / +0x30 are the `Green` / `Yellow` / `Red` / `White` widgets by the
    constructor `FUN_140723740`, sized by `FUN_140721a70`): the adder's float in xmm3 is the Green width, its stack floats the Yellow, Red
    and White ones. Green alone (the olive `Kenshi_LifeBarSkin`, as a character's health): `Condition` / `Building Condition`, the material
    rows, `Door Condition`, a farm's `Growing`, `Plant Condition` and `Number of Plants`, a wind generator's `Wind`, a consumer's `Power`.
    Yellow alone (the tan `Kenshi_LifeBarHealedSkin`): `Power Output` (generator and wind generator), `Fuel Consumption`, `Power In`,
    `Power Out`, `Power Stored`. Both: a gun's `Loaded` (green (loaded + 1 − `+0xe0`) / shots over yellow 1 − `+0xe0`) and a farm's
    `Time left to harvest` (below). **Verified** also on screen (a complete Grain Silo of the player's selected in the original and in
    Meitou at 1920x1080, same save and moment): the `Condition` bar's pixels are the `Kenshi_LifeBarSkin` cell's (about 126,122,75), not
    the Healed cell's (about 175,155,108). Meitou: `BuildingSelection.BuildingRows`, `FarmPanel`; the mods' bars are green too.
    A door's own rows (DoorStuff `FUN_140304120` section 4, **Verified**) come first: `Door Condition`, the number int(progress) and the bar
    progress / target (`FUN_140547200`), tooltip "The door is in good condition." while the progress is 0 or more, else (below 0, after the
    breaking blow) the number in Title and "The door is damaged.". Meitou: `BuildingSelection.DoorConditionRow` from `DoorDetail.Progress`.
  **Observed** (the owner's screenshot of a town house, base game): the header word (`Normal`) and `LifeBar` rows `Door Condition` 10 and
  `Building Condition` 5, full bars: the targets of the door and the house (their materials, all delivered). The name bar read the
  state's own name ("Big Shop") left and the owner faction ("Swampers") right; the info panel `Type:` (the record's name, "Swamp Shack") and
  `Town:`; the stats panel `Open/Close:` "The door is open", `Security:` "Unlocked (lvl 47)" and `Open to public:` "Public", values pale green.
  **Observed** (game data, not the decompile): many shop states carry a generic name (`Shop`, `Big Shop`, `General Shop`, `Bar`); what the
  building is lives in the SQUAD_TEMPLATE named by the state's `squad template`: `building name` ("The Dancing Skeleton") and, for a
  trader, its `vendors` VENDOR_LISTs ("medical and travel supplies"). The owner's screenshot shows "The Dancing Skeleton" in the name
  bar with `Type:` the record. Housing sets `name` (**Verified**) and `squad template` (**Observed**, [town residents](factions-squads-towns.md#town-residents)). Meitou names the building from
  a loaded save's state, else the level state as the boot housed it: `building name` when set, else `name`, else the record, in both UI modes.
  A level state's own `name` never names a building the player's faction does not own: it keeps its record's name, in the player's language,
  until housing names it. The state reader `FUN_140552b70` copies `name` as it stands, untranslated, and skips it while the state source's
  byte `+0x10` is set and the building's faction (vfunc 0x58) lacks the player flag `+0x250` (**Verified**, decompile; that the byte is set
  for level data is **Observed**, below). In the original set to Simplified Chinese, a Wanderer start
  in the Hub shows the Storm House, Small Shack, Market Stall C and five street torches by their records' translated names (风暴屋, 小棚屋,
  市场摊位 C, ...), and its autosave names every building state of the Hub's zone by its record's or its residents' `building name`
  translation, none by the level file's English names, though the level names six torches `Holy Street Torch Broken` (**Observed**).
  Meitou: `ResidentRuins.NameByRecords` at boot; a saved name that is its record's untranslated one (a save written in English, or one
  holding the level file's names) shows the record's name. VENDOR_LIST names are editor
  labels, not display text (**Observed**, base data: `weapon vendor UC big city` is the only vendor list of template `weapon vendor UC big`, whose `layout interior`
  "Weapon Shop" names the Heng shop it houses).
  Meitou (`BuildingSelection`): the header word (Normal, Broken, or a site's construction state); the condition rows as above, the bar
  in the green layer, a finished building's progress being its target (Meitou models no building damage) and the target of a world building or door
  the sum of its BUILDING record's materials; the player's own site gets Dismantle (the furniture text when anything stands in it, else "Are you sure?"; Yes dismantles it at once, `ConfirmDismantle`;
  the mounted refusal comes from the simulation; no inventory warning, as its items drop) and PAUSE CONSTRUCTION (`PauseSite`); the first door's lines come before the house's (Meitou does not focus the
  door object). Open to public on another faction's building is its residents' template `public day`, else the state's `is public day`, at any hour (slot 82; `public night` is
  [never read](locks.md)); a private one shows the line only when its record has an `interior` list (engine choice: the original shows it on every building not the player's). A building of the player's (its site, or a town building whose fixtures the player's faction owns, `BuildingDetail.Owned`) gets the
  buttons: the door lines as full-row buttons, `[UPGRADE]` / `[DOWNGRADE]` on a site (`UpgradeSite` / `DowngradeSite`; a wall's
  `Upgradeable to:` line, `AddWallUpgradeLine`), and in a town, for a record with an `interior` list, the Open to public toggle (`SetBuildingPublic`: a site's `BuildSite.Public`, a town building's flag in the fixtures,
  both saved as `is public day`; a town building set Private drops out of the town AI's wander and bar places). **Observed** (owner's original-game Longhouse screenshot): clicking its price opens a confirmation titled with the building name, asking `Do you want to buy this building for c.{1,num}?`, with Yes / No buttons. For sale and its confirmation use the [house purchase contract](../simulation.md#town-house-purchases). A bought town house gets no Dismantle (**Verified**: 82 of the 85 base-data BUILDING records with an interior or a house/shack name have `creates player town`, so the slot 79 rule
  above hides it in another faction's town); only furniture inside it (its parent the player's) and the rare record without the flag (Outhouse, Ash Dome) get it, not built in Meitou.
  Not built: the original's other consumers of +0xc8.
- **Workers** (`FUN_1403075b0`, **Verified** strings and branch): with raw `max operators` (+0x3ac) 0, `Workers:` `-` with the tooltip "This machine
  is fully automatic." (wind generators); else `{1,num}/{2,num}` operators / +0x3ac, tooltip "The machine is fully staffed." when equal, "The machine is
  under-staffed." (Title tag) when fewer, none when more; the value `#140806`, `#59231a` (Bad) when nobody operates it and +0x3ac >= 1.
- **Door** (DoorStuff slot 40 `FUN_140304120`), then the house's own lines of the same section: 4 `Door Condition`, the number int(progress) of the
  door's own construction state, tooltip "The door is in good condition." while that number is not negative, else "The door is damaged." (Title);
  6 `Open/Close:` with "The door is open / closed / broken" and `Security:` `Locked` / `Unlocked` and ` (lvl {1,num})`, with tooltips ([Tooltips](#tooltips)).
  Value colours: open, closed and Unlocked in `#a8b774`, broken, a closed door that is locked, and Locked in BadBright. For the player's own door both
  lines are `Kenshi_Button2` buttons: Open/Close runs `FUN_140546fb0`, Security `FUN_140547060` ([locks](locks.md#doors); **Verified**: the
  delegates' thunks `140018c69` / `140051faa` jump to them, exe bytes); for others plain text. `Kenshi_Button2` is a template, not a skin: its root
  widget has `Kenshi_Button1Skin` (**Verified**, `data/gui/templates/kenshi_templates.xml`). Meitou: the same lines, the buttons on the player's own
  finished building (`ToggleDoorsOrder` / `ToggleDoorLocksOrder`), over the whole row with no label. The original's button width argument
  (1.0 here, 0.3 for the public toggle, 0.4 for For sale) is the button's share of the row, at its right; at 1.0 the key is not shown
  (**Observed**: the owner's screenshots of a Defensive Gate III and a bought town house, `HudLine.ButtonWidth` in Meitou). Meitou engine choices: a moving door reads by where
  it heads (opening: open, closing: closed), and an open door that wants its lock reads `Locked` with "The door will lock when it closes.".
- **Beds, cages, containers, lamps** (Useable / Storage / Light slot 40 `FUN_140304e90`). Every section sits under a town guard, `FUN_1400f6c20`
  (**Verified**, its disassembly): it climbs to the root object (+0x238's +0x90, a building's slot 0x3d0 parent) and returns the town its handle
  +0x1d0 resolves to (type 0xd TOWN or 0x55), else the nearest non-nest town to +0x48 with no distance cap (`FUN_1409f9100`); null only for a root at
  the origin or a world with no town, so a placed building always passes, a NO_TOWN one too; the player's furniture in the player's building
  shows that building's town (Meitou `BuildingRegistry.TownRoot`). 3 `Town:` (not for NO_TOWN), then with an
  inventory (+0x430) holding no items (its count +0x18 is 0, `FUN_14004a0cf`) `[EMPTY]` in Title `#492620` (the uppercased translation of "Empty" in brackets, empty value; **Observed** decompile), `Training:` (function 7, any `stat used`: the
  label `Training:` with the editor stat name `FUN_140888440` of +0x3f8 appended, no separator, as the label of an empty-valued line; **Verified**
  decompile; Meitou puts a space between), `Cost to use:`
  `Private` (slot 152 rent below 0) or `(Pay c.{1,num})`, 0 included, for function 6 (BF_BED) or 25 (BF_SKELETON_BED) whose owner faction (+0x10) is not the
  player's (+0x250 null) (**Verified**, disassembly 0x140305333..0x140305395: no zero test; [rent](locks.md#beds); Meitou `BedDetail.Cost`), `Lock state:` Locked / Unlocked, `Lock complexity:` `Level {1,num}`; 6 `Healing bonus:`
  `x{1,num}` (beds), `Max Skill Level:` (training); 0xf `Money:`. Turrets, machines, generators and batteries have their own lines
  (`FUN_14030d620`, `FUN_140300090`, `FUN_140307bf0` ...: Working / No power / Out of resource / Output full, power, workers, fuel).
  A town bed (**Observed**, original-game screenshot of a Squin bar): a left click selects the bed itself, not the bar; panel:
  faction, Town, Cost to use `(Pay c.100)`, Healing bonus `x4`, Condition; no door rows. Any other furniture with collision is selected the same way, before the house around it
  (**Observed** in The Hub's bar and street: stools, benches, sitting pillows, tables, shelves, ceiling lamps, torches); a rug (record `Carpet`,
  parts but no collision, [collision](../formats/collision.md)) is not (**Observed**, the same bar). A seat's panel (**Observed**): its name and
  owner faction, `Town:` The Hub, `Workers:` 0/1, `Efficiency:` 0%, `Max efficiency:` 100%, Condition. Meitou (`BuildingSelection.PickFurnitureAt`):
  beds, containers and cages by their fixtures, seats by their seat spots, everything else of a town building's interior layout but nodes
  (`TownBuilding.Pieces`: tables, shelves, lamps, locks, dummies, workstations) by its own collision; the panel has the name, owner, the town of the
  house it stands in and Condition, a container's or cage's `Lock state:` and `Lock complexity:` when it has a lock (`BuildingDetail.Lock`; a town bed and a seat, which have none, show neither, as in the original's panels above), `[EMPTY]` when the container's inventory (a machine's, or a town container fixture's) holds no items; a training dummy adds `Training:`. In a town
  or not (the town guard above), furniture and level buildings of
  the original's UseableStuff, StorageBuilding and LightBuilding add section 6 as above (`UseableLines`): Workers, Efficiency / Max efficiency or a
  dummy's `Max Skill Level:`, and a consumer's `Power:` granted/draw (a layout object's on its house's town frame). So a town safe (`General storage`, function 13, BUILDING `max operators` −1,
  functionality 5) reads `Workers:` 0/5 and `Efficiency:` 0% (**Verified** decompile: the UseableStuff constructor `FUN_1402a0900` sets +0x3ac
  through `FUN_14029e460`, the BUILDING's value or else the functionality's, and `FUN_140304e90` has no storage exception; **Observed** in the original 1.0.65 through the Kenshi harness: a Machinists' Safe in Stoat
  reads `Workers:` 0/5 and `Efficiency:` 0% in Bad, `Max efficiency:` 100%). Inputs without a machine of the player's: condition 1 (0 destroyed, as the
  Condition row), yield 1, `output rate`, a light's slot 164 (interior furniture of a house, else not daytime), and for a level building that
  draws power its town frame's grant (`ProductionSystem.LevelPowerOf`: the level generators' output shared out over the town's draws and the
  player's machines of that frame, ascending). Which class a BUILDING gets (**Verified**,
  factory `FUN_14057cc70`, after the wall-gate, links-together and farm tests): with a functionality, 0 and 0x12 a plain building, 1/4 Production,
  2 Storage, 3 Research, 5/0x17 Generator (WindGenerator without inputs), 8 Torture or UseableStuff (by a test not read), 10 Crafting, 0xc Turret,
  0xe Furnace, 0xf Light, 0x1a RainCollector, any other UseableStuff (`FUN_1402a0900`): beds, dummies, chairs (17), thrones (24), general
  storage (13), tables. A camp's Campfire and Camp Bed select too (**Observed**, a Dust Bandit
  camp near The Hub), the Campfire though its part has no `xml collision` (base data); its panel says it is out of fuel while it burns. Meitou: a
  camp bed by its bed, any other camp building (`WorldSnapshot.NestBuildings`) among the buildings by distance, by its collision, else the hull of
  its parts' bounds as a site without collision (`BuildingSelection.PickCampBuildingAt`); its panel has its name, owner and Condition.
- **Richness** (**Observed**, ProductionBuilding slot 40 `FUN_1402ffeb0` section 6 calls slot 186 `getGUIFertility` `FUN_140309a40` first): for function 1 or 27 with a
  functionality, a line by `world resource mining`: 1 `Iron Quality:`, 2 `Stone Richness:`, 3 `Copper Quality:`, 4 `Carbon Quality:`, 5 `Water Available:`, 6
  `Ground Fertility:` (other: no label); value `{1,num}` of int(yield × 100) (slot 92, no `%`), coloured r = clamp(0.8 − y), g = clamp(0.8 y), b 0.1; tooltip "The
  richness of natural {1} present in this location. Anything over 50% is considered good.", {1} the resource's name (`FUN_140a0c300`: Iron, Stone, Copper, Carbon,
  Water, Fertility) lower-cased. No owner test: rocks, NPC and player mines and wells; farms override slot 186 with their crop lines below. Meitou: the player's machines and rocks (before mining too,
  `WorldSnapshot.InspectedRichness`); a mine without a resource shows no line; a town building's by its `townwork:` machine.
- **Production building** (**Verified** decompile of ProductionBuilding's slots, the strings `OK` / `-` / `+` read from the exe bytes; the formulas match the owner's
  screenshot of a worked Iron Resource: Iron Quality 100, Workers 1/3, Efficiency 40%, Max efficiency 120%). Section 6 (`FUN_1402ffeb0`) is slot 186 (richness),
  155 (Workers, `FUN_1403075b0`), 154 (`FUN_140306050`), 153 (power, `FUN_140307bf0`); section 4 is slot 114 (header word), 115 (Condition rows), 153.
  - Slot 154 (shared by Storage, Research, Furnace, Crafting, Turret, Light, Generator, WindGenerator, RainCollector and Torture buildings; farms below): share =
    operators / raw `max operators` (1 when 0), work = slot 109 (health × power) × share × 100, max = slot 119
    (`FUN_140546d10`: yield slot 92 × `FUN_140297b70`, `output rate` +0x1a8 × the research production mult). `Efficiency:` int(max × work)`%`, value `#140806`
    when work >= 90 else `#59231a`; `Max efficiency:` int(max × 100)`%` in `#140806`; labels Main. Both carry a rows tooltip that starts with slot 156:
    ProductionBuilding's `FUN_14030a130` (also Farm, Furnace, Crafting, Generator, WindGenerator, Torture): `Max possible efficiency:` int(rate × 100)% (Main) and, for function 1 / 27 with a resource, `Iron / Stone / Copper / Carbon / Water
    under ground:` or `Ground Fertility:` with n = int((1 − yield) × rate × 100) shown as `+` −n% when n < 0, else −n% (`#59231a` when yield < 1, else `#140806`);
    Useable / Storage / Light / Research `FUN_140305d70` only the rate row, Turret `FUN_14030cb40` only `Max possible efficiency:` int(slot 119 × 100)%,
    RainCollector `FUN_14030b460` only `Rain strength:` int(r × 100)% (Main, Bad at r <= 0), r (`FUN_140298400`) = the `wetness` (WEATHER loader
    `FUN_1409de7b0`, +0x94) of the current weather of the region at the building when slot 59 is null or +0x240 is set and that weather's `affect type` is not 2
    (acid), else 0. RainCollector's slot 109 (`FUN_140298470`, **Verified**) is r × the common slot 109, so its Efficiency and its production (slot 150
    `FUN_140298700` reads slot 109) are × r; Max efficiency is not. Its slot 114 (`FUN_140301410`): when not broken, complete and not output full (status 1),
    `Collecting` (Good, "Rain is being collected.") while r > 0, else `Not Raining` (Bad, "It is not raining. Nothing to collect."); otherwise the common chain.
    Efficiency then adds `Damage:`, `Power:` (only for a consumer, `power output` < 0) and `Num workers:` (raw max = operators), each `OK` (Good) or `-`
    int((1 − kept) × rate × 100)% (Bad), and `Total:` the line's value (Main); Max efficiency adds only `Total:`. Slot 109 (`FUN_140296e00`) = 0 when slot 164
    fails, else the construction fraction (`FUN_140547200`, progress / target capped at 1) × granted / demand (1 without demand). Slot 164 (**Verified**) is
    `FUN_1400f6d50` (always true) on every class but LightBuilding, whose `FUN_140297890` is true when slot 59 (`isIndoors`, KenshiLib 1ce4a16; [lights](../formats/lights.md#when-a-light-is-on))
    is set, else only while it is not daytime (`FUN_14066cb20`, sunrise < hour < sunset): a lamp outdoors shows Efficiency 0% by day (and draws no power, slot
    163 `FUN_140299630` asking slot 164 first). The Damage and Power rows read their own values, not slot 109.
  - Who shows it (**Verified**, each class's slot 40): ProductionBuilding's `FUN_1402ffeb0` (also Generator, WindGenerator, RainCollector, Torture), Research
    `FUN_140309680` and Crafting `FUN_1402ff070` in section 6 as 155, 154, 153; Useable / Storage / Light `FUN_140304e90` (behind the town guard of [Beds, cages, containers, lamps](#selected-building)) in
    section 6 as 155, 154, 153 (power), except for function 6 (BF_BED; slot 94 `FUN_1400f6b30` is the function +0x158, 27 for a mine whose `FUN_1405946f0` fails)
    `Healing bonus:` `x{1,num}` of the float +0x1a4 instead of all three, and for function 7 (BF_TRAINING, +0x158) `Max Skill Level:` int(+0x1a4) − 1 with the
    tooltip "This is the maximum skill a person can train up to using this equipment. For anyone higher it is a waste of time." instead of 154; BF_SKELETON_BED
    (25) gets 155, 154 and 153 and no Healing bonus (**Verified**, the section 6 branch of `FUN_140304e90`). +0x1a4 = `output rate` × `production mult` ÷ raw `max operators` when above 1 (`FUN_14029e460`; Bed 8, Camp Bed 4, dummies MkI–III 6/11/16
    by the probe of the merged data). Turret `FUN_14030c2a0`: section 6 the gun's slot 14 lines then 154, section 7 (`ExtendedStatsText`) 155 then 154; Furnace
    `FUN_14030b750` draws its own section 0xf (`Total Metals:`, the `Active:` toggle) and hands every other section to `FUN_1402ffeb0`, so 155, 154, 153 as a
    production building.
    Meitou: a town's layout battery bank shows its own machine, which its town's frame charges (`ProductionSystem.PieceWork`), and before its town registers
    a view as below. A town's turret, generator, research bench or crafting bench (a level building or a layout object) has a machine only once a worker or the player's
    order comes, so its lines come from a machine made for the inspected building alone that never joins the world, with its save's inputs and state and its
    town frame's output, load and grant (`ProductionSystem.TownMachineOf`, published as `WorldSnapshot.InspectedTownMachine`); once its own machine is made,
    that one's workers and inputs with the same power and wind figures.
  - Farms (FarmBuilding slot 40 `FUN_1400e21a0` runs `FUN_1402ffeb0` first, so section 6 is its own 186, 155, 154, 153): Workers (`FUN_1400e0020`) is `-` with
    "No workers required until the crop is ready to harvest." while grown (+0x518) is below 1, else the common line. Efficiency (`FUN_1400e2d50`) only on a farm
    with +0x558 set, which the constructor `FUN_1400e8420` sets when the FARM_DATA's `fertility effect` is 0 (hydroponic and indoor farms): one line, no Max
    efficiency, no operator share: `Efficiency:` int(max × slot 109 × 100), × the `drought multiplier` (+0x550) while the production state is 0 (out of water);
    `#140806` when slot 109 × 100 >= 90, else `#59231a`. Its tooltip has no slot 156 rows: `Damage:` and `Power:` (a consumer; granted / slot 163, which on a
    farm `FUN_1400df330` is |power output + research increase|, no operator share) as above, `No Water:` int((drought − 1) × 100)% (Bad) while out of water,
    `Total:`.
    **Farm panel** (**Observed**, 1.0.68 decompilation `FUN_1400e09b0` slot 186, `FUN_1400e21a0` section 4; constants checked in the exe data):
    the clean GOG `Kenshi_MainPanel.layout` supplies Stats and MedicalPanel/LifeBar rows; `Kenshi_GenericBuildingWindow.layout` supplies only the
    separate input/output window. The farm replaces Ground Fertility with `Crop Yield` and `Growth Rate` (no colons), then the existing `Workers:`.
    Yield = clamp(0.5 + 1.5 × average effective Farming / 100, 0, 1) × crop match × fertility; without workers the skill factor is 1.
    Growth rate = fertility × health × power when it consumes power (otherwise no health/power factor), × drought multiplier in state 0.
    Both display int(value × 100)`%`, Bad below 0.3. Yield's tooltip has Environment, Farmers Skill (the clamped skill factor, `--` without workers)
    and the yield explanation, adding the crop-suitability warning below 0.15. Growth's tooltip has normal growth hours, Environment Effect
    (omitted for hydroponics), Power (consumers), No Water (state 0), and actual hours int(growth time / rate), `-` at zero rate.
    After building Condition, the bars are `Growing` (clamp((growth − plant start)/(1 − plant start), −0.5, 1), percent rounded with
    floor(x + 0.5), `--` at fertility <= 0.01), `Plant Condition` (clamp(1 − death/death threshold, 0, 1), floored percent),
    `Number of Plants` (layout count − harvested, fill remaining/count), and `Time left to harvest`. The last is hidden/disabled while growth <= 1
    or death >= threshold; otherwise hours = harvest time × max(2 − growth, 0) + death time × (threshold − (growth >= 2 ? death : 0)), floored,
    with `hr`/`hrs`. Its yellow layer is hours/(harvest time + death time × threshold); the green one over it is the same, or zero when
    drought death time > 0 and the first water input level is 0 (a dry crop's bar is yellow).
    Meitou: `FarmPanel`, `FarmView` (immutable crop data, planting start, average farmer skill and water level); no simulation/save formula changes.
    No owner test (**Observed**, decompile: `FUN_1400e21a0` gates the bars on the build state's complete flag alone, `FUN_1402ffeb0` tests no owner):
    a town's farm, well or other producer shows its stats and bars on a left click as on its Loot order (`BuildingSelection.PanelMachine`, its
    `townwork:` machine); its window opens only by Loot.
  - Turret gun lines (**Observed**, `GunClassTurret` slot 14 `FUN_14030d620` section 6; the base `GunClass` `FUN_14030ce20` draws only section 4's `Loaded` bar;
    suffixes `x` / `*` / `+` **Verified** exe bytes): P = gun slot 19 (0.8 e + 0.2, e = slot 109), M = slot 18 (mount), h = `FUN_140435f60` from the building to
    gun `+0x118` (the last aim point, written with the building's `+0x4a8` by slot 5 `FUN_140435100`; 1 while it is 0), D = Building slot 120. Lines (labels Main,
    value rounded half away from zero by `FUN_1409b32b0` except Damage, truncated): `Damage:` D·P·h·M; `Deviation:` u `*`; `Range:` P·range·h·M × 0.1 `m` (Meitou: in yards, `N yd`, while the Speed units setting is mph);
    `Aim speed:` P·`aim speed`·M `x`. u = max(0, lerp(t, deviation `+0x10`, 0)) (`FUN_1404351b0`), t = 50 × gun `+0x2c` + 50 × the user's perception level
    (stat 24 with injuries, `FUN_140884ac0`; 0 without a user), where `+0x2c` = the Turrets level × 0.01 written by gun slot 16 (`FUN_140446ef0`, with the user hand
    `+0x30`) every frame of the reload step (`FUN_140437ce0`) and on each shot; both stay when the gunner leaves. So t >= 1 for any user with perception and
    the line reads 0 (the shot's own t is 0.005 × (skill + perception)). Tooltips are built only while the tooltip window is
    showing (**Observed**: `FUN_14091ffc0` is getVisible on `+8` of the `ToolTip` object that `DAT_1421337c0` slot 14 returns, class built by `FUN_140920d10`), so
    a hovered line first shows its empty list and the next panel refresh fills it. Meitou always builds the rows (a line without rows has no tooltip to
    show, so the gate would hide them for good): Damage `Default damage:` int D, then the shared rows, `Wall bonus:`, `Height advantage:`, `Total damage:`; Range
    `Default range:` int(range × 0.1) m, shared, wall, height, `Total range:`; Aim speed `Default aim speed:` int `x`, shared, wall, `Total speed:` P × aim speed
    (2 decimals, no M) `x`; Deviation `Base Accuracy Deviation:` (1 decimal `*`), `User Skill:` int(`+0x2c` × 100), `User Accuracy Deviation:` u (1 decimal `*`),
    then the text "The amount of accuracy error, in degrees. Higher numbers are poor, 0 is perfect accuracy.". Shared rows: `Power supply:` int(min(1, granted
    / demand) × 100)% (Bad) when below 1; `Condition:` int(construction fraction × 100)% (Good from 95, else Bad) when below 99. `Wall bonus:` `+` int((M −
    0.99) × 100)% (Good when M > 1, else Bad: +1% without a wall); `Height advantage:` `+` int((h − 1) × 100)%. Section 3 (`FUN_14030c2a0`, **Verified** by
    disassembly, constants from exe bytes): `Height:` int((building y `+0x4c` - y) x 0.1) `{1,num} m` with y the gun's last aim `+0x11c`, or the ground under the building while it is 0,
    "The turrets height above the last target we aimed at.", left out when slot 0x268 answers, or slot 0x270 answers and slot 0x228's byte is set (not decoded); `Height bonus:` `+`
    int((h - 1) x 100)% with "The additional bonus to range, speed and power that resulted from having a height difference of {1} above the last target." ({1} the height text
    between the Title and ink tags; the "penalty ... below" text only when h < 0, which h never is). Section 4 (base `GunClass` `FUN_14030ce20`, **Observed**): `Loaded` bar
    `{1,num}/{2,num}` (gun `+0x20` loaded, `+0x1c` num shots), filled (loaded + 1 - `+0xe0`) / shots; rows `Base Reload Speed:` `{min}-{max} seconds` (`+0x24`, `+0x28`, 2 decimals),
    `User Skill:`, and with a user `User Reload Speed:` from its stat 0x23 (Crossbows) through `FUN_140436010`. Meitou: `AddHeightLines` reads terrain height until the first aim,
    `LoadedRow` (1 - `+0xe0` as the share of the running reload still to go, 0 while none runs; User Skill as the Crossbows level). `+0xe0` is the done share
    (State line above), so the bar drains from (loaded + 1) / shots to loaded / shots while a reload runs, then shows the new loaded / shots.
    **Verified** (1.0.68 Steam, TurretBuilding slots 40, 114 and 119): a turret's max efficiency is the research production multiplier. Its output rate
    supplies gun damage. Section 4 shows Condition, Loaded, then the consumer's Power bar (granted power, filled by granted/demand).
    After Broken and Under construction, the header is Reloading... for an empty gun with positive reload progress, Unused with no operator,
    Tracking with a positive turning speed, else Ready. Tracking can therefore show while the gunner has no target.
  - Slot 114 (`FUN_140300090`), first match, all but Working in Bad with a tooltip: Broken, Under construction, Switched off (off with demand), No power, Production
    queue empty (status 3), Out of resource (status 0 and slot 149), Output full (status 1), No power (demand > 0, granted <= 0), No workers (raw max > 0,
    nobody), Working with the tooltip of slot 168 (`FUN_1403094b0`, every class; **Verified**): P = `power output` + research increase (`FUN_1402976a0`);
    P > 0 gives share = slot 166 (output now; ProductionBuilding `FUN_1402976e0`: construction fraction × P while `power on` and not an empty battery) / P,
    else demand (slot 163) > 0 gives granted / demand, else none; a share at most 0.9 reads "This machine is working fine, but due to low power is only
    operating at {1}{2,num}% {3}of its full potential." ({1} `#492620`, {2} int(share × 100), {3} `#140806`), otherwise "This machine is working fine.".
    Generator (`FUN_140300b40`) and WindGenerator (`FUN_1403011e0`) states run this word chain first and then override it (a generator reaches Switched off,
    No workers or Working: `FUN_140299370` is true for output > 0 without a store). Generator: `Out of fuel` (Bad, "It has ran out of fuel. Find some more fuel
    and fill it up.") when slot 149, over any word; then, while `power on` and store +0x3c8 > 0 and the building's town has a grid (town slot 0x268): charge
    +0x3c4 at least `FUN_140297650` (store + research, × the construction fraction) `Fully Charged` (Good, "This battery is fully charged."); charge <= 0
    `Empty` (Bad, "This battery is flat, it needs to be charged up."); else the grid's charging flow +0x488 > 0 `Charging` (Good, "This battery is being
    charged."), its draining flow +0x484 > 0 `Draining` ("This battery is in use and being drained of its power."), else `Stored` ("This battery is not in
    use."). WindGenerator: `No Wind` (Bad, "There is currently not enough wind to drive the machine.") when it has no rotor or the rotor's speed
    (`FUN_1404cbd90`) is <= 0, over any word. Slot 166 of a generator (`FUN_140297760`) = construction fraction × P while `power on`, not (slot 149 with a fuel
    inventory) and not an empty store, else 0; a wind generator's (`FUN_140297810`) = rotor speed × that, 0 below 1. So a Working generator's tooltip share is
    its construction fraction (wind: × the rotor speed). Meitou: the tooltip on every Working word (consumers by their grant, generators as above); the
    battery words read the town grid's flows (`Machine.GridCharging` / `GridDraining`, from `TownPower`).
  - Rocks (**Observed**, same screenshot): the name bar's right is the player's faction ("Nameless"); the medical rows are `Condition` 2, full: the target of
    `build materials` 2. Owner (**Verified**, decompile): the foliage system (`FUN_1406d2410`, "building type") makes a rock with no owner, town NO_TOWN (the
    town list's `noTown` +0x180f8, KenshiLib 1ce4a16; `TownNull`, constructor `FUN_140934fe0`: TOWN `NO_TOWN` "Nowhere", explored, owner `nofac` via
    `FactionManager::getEmptyFaction` `FUN_1402e7b00`), so the factory gives it the town's faction `nofac` ("No Faction"). `Task_OperateMachine` slot 1
    (`FUN_14035b430`, the task's start at the machine) on a building with `is foliage` (+0xc0), not a chair, run by a character of the player's faction (+0x250) sets
    the building's faction to the character's (slot 20) unless it is already a player faction, and then, when the town at its position (`FUN_140928890`) is a
    player's, its town to that one. So slot 113 reads the player's faction once a player character starts working the rock; before, "No Faction" (**Verified**:
    every class branch of the factory builds the town hand from the town's own handle, `FUN_1407925c0`, and NO_TOWN's is type 0xd, registered in
    `DAT_142133fc8`, the registry `FUN_1400f6c20` → `FUN_1409f9100` asks for a type 0xd hand; NO_TOWN is explored, +0x181 = 1, and not secret).
    No rock state was seen in the original's saves (**Observed**); Meitou saves a worked rock ([rock machines](../formats/save.md)). Meitou: `ProductionSystem` sets the rock's owner on arrival, its town by the outposts' radius
    (`RichnessView.Owner` / `TownName`); `Town:` shows only that town.
  Meitou (`ProductionWindows`, `MachineSnapshot.Efficiency` and `Panel`): the lines per class as above, unmined rocks too (0 workers), the turret's
  section 7 in `ExtendedStatsText` while the panel is expanded; the turret's gun lines from `WorldSnapshot.InspectedTurret` (`CombatSystem.TurretPanelOf`; a
  player turret's M is 1 as in Meitou's shot); health is `Machine.Health` (progress / target),
  which also scales production (`WorkFactor`) and the sound efficiency; slot 164 is `Machine.Active` (a BF_LIGHT machine outdoors by day, from `World.Daytime`
  which the host sets from its clock, is inactive: no demand, efficiency 0; indoors = `is interior furniture` and a parent building). Mines and rocks get the header Output full / No workers /
  Working (plus the power words); a bench or furnace keeps Meitou's status words (Working / Output full / Idle). The output's stock has no line in
  any class's panel (**Verified**: no string of the slot 40 functions above or of slots 186, 155, 154 and 153 names the output item or its amount; and against a 1920x1080
  shot of the original with a player outpost's complete Grain Silo selected, nothing researched: Info `Town:` then the `Dismantle` button, Stats 1
  `Workers: 1/1`, `Efficiency: 100%`, `Max efficiency: 100%`); it shows in the building's window.
- **Window.** Selecting a complete building of the player's faction opens its window (Building slot 38 → `FUN_1406e6640`; one window per
  building, made on first use by slot 48). **Verified** (decompile): `FUN_1405504a0` and `FUN_140729c80` open it only when slot 0x228 (complete)
  is set and the owner faction (slot 0x58) has `+0x250`, so another faction's machine or farm shows its window only through an order (Loot, #1155); a town building of the player's opens its own.
  Meitou: in multiplayer the same for another clan's building site (`ProductionWindows.OpensOnSelection`), whose Loot mutual war may refuse (#2438);
  its panel is another faction's building's (no buttons), and the world takes its power and battery switches from its owner alone. Classes from RTTI vtable names, layouts **Verified** (each layout string is referenced only by
  the base constructor listed):

| Building classes | Window class | Layout |
|---|---|---|
| Storage, Useable, Turret, Light (when they have an inventory) | BuildingContainerInventoryLayout | `Kenshi_InventoryGenericWindow` (`FUN_140154cd0`) |
| Farm, Production, Generator, WindGenerator, RainCollector, Torture | ProductionInventoryLayout | `Kenshi_GenericBuildingWindow` (`FUN_140155f90`) |
| Furnace | FurnaceInventoryLayout | `Kenshi_GenericBuildingWindow`, plus `OutputDataPanel` |
| Crafting | CraftingInventoryLayout | `Kenshi_GenericBuildingWindow`, `QueueButton` captioned "Queue...", `CraftingName` |
| Research | research inventory (`FUN_140155910`) | `Kenshi_InventoryResearchWindow` |
| Building (houses), Door, Gateway, Wall | none (slot 48 returns 0) | - |

**Observed** (issue #561 screenshot; installed `Kenshi_InventoryGenericWindow.layout` read): the generic storage layout's `TypeText` uses
`Kenshi_GenericTextBoxFlat`, which draws a panel even with an empty caption. Meitou hides it when there is no restricted-item name, so general
storage has no blank heading panel over its inventory grid.

Generic inventory sizing (**Verified**, Kenshi 1.0.68 decompile `FUN_14014e530`, fixed `FUN_14014e870`): set the grid to cells × skin cell size;
grow the frame only by positive differences from the layout's initial grid. Generic storage and research grids centre in `Content` on both axes;
fixed backpack grids centre horizontally and retain their top offset. No 80%-of-screen height cap or added scrollbar. `BackpackInventoryLayout`
(`FUN_140155d30`) uses `Kenshi_InventoryGenericFixedWindow`; Meitou uses it for player, pinned and looted bags. Ordinary containers use the generic
storage layout, with ARRANGE for unrestricted grids, rather than the research layout. Meitou preserves the frame's natural dimensions even when
larger than the viewport; visible pixels remain clipped to the screen.
The fixed backpack layout uses a horizontal canvas at least 1920 px wide per 1080 lines so ARRANGE retains room for its caption on narrow screens.

Character main-grid alignment (**Verified**, `FUN_14014eee0`): after setting section dimensions, keep `main`'s original bottom edge by shifting its
top and `InventoryMainTitle` together. The character frame keeps its layout size. Meitou applies this before drawing the cells, including pinned
and looted character windows; resizing the grid downwards alone can otherwise overlap ARRANGE.
Meitou resolves the horizontal layout fractions on a canvas at least 2048 px wide per 1080 lines for humanoids and 1920 px for animals, keeping
the equipment columns wide enough for their height-scaled cells at narrow aspect ratios. When an animal's `main` grid is open and larger than
the stock `Kenshi_InventoryAnimalWindow` slot (such as a Cleanser Unit's 18 × 18 grid), `InventoryGeometry.FitAnimal` grows the frame by the
positive overhang and widens `MainSectionName` to centre over it.

`Kenshi_InventoryResearchWindow` (**Verified**, layout read): `ResearchButton` "SHOW RESEARCH" over `backpack_content`, `ArrangeButton` "ARRANGE" under it
(HCenter Bottom). Meitou: ARRANGE arranges the bench's grid as an inventory's (`ArrangeMachine`, `InventoryCommands.Arrange`; #639).

`Kenshi_GenericBuildingWindow` (**Verified**, layout read): Window `Kenshi_WindowCX` captioned "BUILDING NAME", layer Window; `CraftingPanel`
(`CraftingName`, `QueueButton` "QUEUE..."), `TitlesPanel` (layout INPUTS / OUTPUT, but the constructor `FUN_140155f90` **Verified** overwrites them with the translated `Input` / `Inputs` by the input count, hidden at 0, and `Output`), `Input1Panel` / `Input2Panel` (`InputNText`, `InputNStatusText`,
slot `inN`, `InputNProgressBar`), output (`out` slot, `OutputProgressBar`, `OutputText`, `OutputDataPanel`). The `inN` / `out` inventory
sections are the recipe item's `inventory footprint width` × `inventory footprint height` cells (**Verified**, `FUN_14029e7b0` code read); a crafting bench's `out` is as large as the largest thing it makes
([Crafting](buildings-production.md#crafting)). The grid geometry is **Verified** by the original layout and the decompiled layout setup routines (Kenshi 1.0.68):

- `FUN_1401536c0` gets the cell dimensions from `Kenshi_InventorySlotSkin` (25 × 25 in the clean GOG skin).
  Meitou reads both dimensions from the loaded skin too, including UI mod overrides, for grids, items and pointer placement.
- `FUN_140155f90` removes the crafting row for non-crafting buildings, moves the titles and contents up, and shortens the frame by that row's height.
- `FUN_140150e20` (production), `FUN_1401524f0` (crafting) and `FUN_140151a30` (furnace) size each section to its cell dimensions, grow its panel by
  the positive difference from the layout slot, stack inputs vertically, and put the output column immediately beside them. The outer frame
  changes by the difference between the initial and final content dimensions; crafting/furnace width never shrinks below the initial frame.
- `FUN_140151a30` sets the furnace's `OutputDataPanel` to fill the output column below `OutputPanel` (its height the column's less the panel's).
  Meitou keeps it at least two data rows high, growing the column, so the Active row is not cut off when the output is about as tall as the grid.
- Grids and bars centre independently in their content panels. A panel's growth moves its bottom-aligned bar with it, retaining the layout gap.
  Output-only production retains one panel column, with its header aligned over it. No previous frame participates in sizing.

Meitou: `InventoryGeometry` resolves real positions once, preserves child alignment during panel growth, then binds the complete geometry before
placing the window. `ProductionWindows` supplies the section dimensions for every production/crafting/furnace window (#671).

Crafting window contents (**Verified**, `CraftingBuilding::updateInventoryWindow` `FUN_1402b6110` and the `BuildInventoryLayout` setters `FUN_14014db60` ... `FUN_14014e330`; field
names KenshiLib 1ce4a16, **Observed**). Each `inN` and the `out` section get a plain `ImageBox` child made by the layout constructor (`FUN_140155f90`): top-left aligned, no mouse
focus, alpha 0.35, depth 1, hidden; given an item it takes the item's icon texture and its footprint size (`inventory footprint width/height` x the cell size) and shows only
while its section is empty, so a faded picture of the expected item fills the empty slot. Per input k: `InputNText` the ingredient's name (`-` with none); `InputNStatusText`
"Empty!" (`#afa68b`) when the section is empty and its amount is 0, "OK" (Good) when empty with amount above 0 or when the first item there is the ingredient, else "Invalid item!" (Bad);
`InputNProgressBar` the amount x 100 (0 with no ingredient); the ghost the ingredient's item, shown when the section is empty and the input is enabled. Output: with a current output
entry (building +0x448: progress, record) whose progress is below 1, the `out` ghost is the Item held by the queue's front entry (`crafting` deque; each queued craft holds the
ready-made Item it will produce; shown while `out` is empty), `OutputText` that Item's name (slot 1), `OutputProgressBar` progress x 100 and `CraftingName` `#afa68b` + the entry record's
name (both a weapon's type alone, see [Craft tab](#craft-tab), crafted names); otherwise ghost none, `OutputText` `-`, bar 0 and `CraftingName` `#afa68b` + an empty string. The layout's setup (`FUN_1401524f0`) writes "Nothing Queued" into
`CraftingName` (so it shows only until the first update) and `OutputTitleText` the translated "Output" upper-cased.
Meitou (`ProductionWindows`): these texts and ghosts for crafting benches; a section with [leftovers](buildings-production.md#crafting) shows the first leftover stack and "Invalid item!"; the output ghost is the queue front's item (its record and model); a section the bound craft takes nothing from (`InputSlot.Idle`) shows `-`, no status, bar 0 and no ghost, drawn disabled while empty, and takes no item (#951).

Production window texts (**Verified**, the window constructors in vtable slot 48: `FUN_14029a1d0` for ProductionBuilding and FarmBuilding, and the setters
`FUN_14014db60` / `FUN_14014dc70`, code read; and a 1920x1080 frame of the original with a Grain Silo holding
wheatstraw and strawflour selected): `InputNText` is input N's item name and `InputNStatusText` an empty string, `OutputText` the output item's name alone.
The update (slot 179, below) writes only the bars, so the window never shows a stock count; the stock is the item stack in the `inN` / `out` slot. Meitou: the same,
for every production window (`ProductionWindows.BindInputs` / `BindOutput`).

Production window bars (**Verified**, ProductionBuilding slot 179 `FUN_140298810`, also FarmBuilding's slot 179; setter `FUN_14014dd60`, x 100 (`DAT_141683250`) rounded):
each `InputNProgressBar` is input N's level, `OutputProgressBar` the current output entry's progress (+0x448), 0 without one. On a farm that entry is
the plant being harvested: its progress is the harvest progress `FUN_1400e59e0` adds to, reset to 0 per plant and at replanting (`FUN_1400e48e0`),
kept while the output is full; the farm tick does not touch it, so the bar is empty while the crop grows and fills once per plant. Operating
a machine draws no floating bar over the worker (`Task_OperateMachine` is not a `ProgressBarTask`). Meitou: `FarmView.HarvestProgress` (#981).

Inventory opening geometry (**Verified**, `FUN_1406e4960`; constants `DAT_141696c74` = 0.05 and `DAT_14167e8d8` = 0.5): independent character
windows start at the integer margin `0.05 × min(screen width, screen height)`, after other inventory windows on that row. A full row advances by
twice the margin, trying up to five rows. A linked target starts immediately at its partner's right edge and top; each character's bag precedes
that character, with no six-pixel gap; nothing keeps the row on the screen, so a row wider than it runs off the right edge. Pinned characters use
the same independent placement search. A selected building's own window (`FUN_1406e6640`) puts its bottom-left corner on a point the HUD
stores when it is built (`FUN_14072d3b0`): the collapsed information panel's `ExtendingPanel` left edge, and its top less 1 % of the screen
height (`DAT_141682ad8` = 0.01), so it sits just above the panel and scales with the HUD. **Observed** with the harness (1.0.65): the collapsed
`ExtendingPanel` is 333 x 363 with its top at 717 at 1920 x 1080, 277 x 302 with its top at 598 at 1600 x 900, its left at 0 in both, so the
point is (0, 706) and (0, 589).
Meitou fix: [above the extended panel](../optional-fixes.md#building-window-over-the-extended-information-panel-1544).
Meitou retains fractional coordinates.

The inventory windows' manager (`DAT_1421337b0`, **Verified**, decompile) keeps one main window (the first living character of the player's
opened), one target (a container, building, body, trader or a second own character) and the selected building's own window. Closing the main
window closes the target and closing the target closes the main one (`FUN_1406e53d0`), whatever closes it: the inventory key (`FUN_140724980` →
`FUN_1406e6f10` closes the lead's open window), a window's close button, or the target going away. An order that opens a looter with a target
(`FUN_1407918a0`: loot, container, storage, trade) first closes every inventory window (`FUN_1406e5740`), then opens the looter at the margin
(bag first) and the target at its right edge (`FUN_1406e4960`). Selecting a building opens its own window (`FUN_1406e6640`) beside a target
already shown, and a selection change closes only that own window (`FUN_140729c80` → `FUN_1406e67f0`), so a storage opened by order stays
open ([Meitou fix](../optional-fixes.md#two-storage-windows-at-once-1590)). Opening the own window sets only its own position; nothing else
moves. Every inventory window is entered in the manager's link table when made (`FUN_1406e5260` → `FUN_14070f2a0`; an order then sets the pair's trade and take/put flags), and a right click on an item moves it
to the first other window in that table, that window's bag first (`FUN_140714a20` → `FUN_14070dcd0`, the move `FUN_140713d20`). The table
is a tree keyed by the window's address, so with three windows of different owners open the partner is not fixed. Meitou (`WorldMap`): an
item of the inventory goes to the shown (target) window, one of a machine or loot window to the inventory, or while it is closed to the
pinned window on top (`WorldMap.WindowPartner`, #2915). Esc (`FUN_140917120`): with an inventory window, the prospecting window, the options panel or the overview shown, one press closes every
inventory window (`FUN_1406e5740`) and hides the options, prospecting and in-game New Game panels (with its advanced options), and no game menu
opens. **Observed** with the harness (1.0.65, 1920 x 1080, 2026-11-17): Esc with only the overview open closes it and opens no menu; Esc with
the inventory and the overview, or the inventory and the stats window, closes both in one press, and the next Esc opens the game menu; Esc
with only the stats window open closes it and opens no menu; the inventory opened with [I] has its top-left corner at (54, 54), the margin.
A search order on a barrel (Stoat) opened, top-left corners: the looter's bag (54, 54) 240 x 296, the looter (294, 54)
498 x 618, the barrel's STORAGE (792, 54) 190 x 227, edge to edge. [I] then closed all three; [I] again opened only the bag and the looter, at
the same places. Meitou (`InventoryLayout.PlaceWindowRow`, `ProductionWindows`
(`OwnMachine`, the `-own` machine screens), `TradeWindows`, `PlayerInterface.EscapeCloseAll`, #834): the same for loot, containers, storages
and trade, the order closing the pinned windows; a storage of the player's still selected goes back to its own window when the inventory
closes, as observed below; Esc closes the inventory, prospecting, overview, stats, New Game and settings windows together.

Opening (**Observed**, owner's screenshots of the original, 2026-10-24): selecting a machine, bench or storage shows its window alone, with no inventory.
A right click that sends a character to a storage opens the character's inventory with the storage window beside it; once the inventory closes, the
storage window is back where it stood (the screen's lower left). Meitou: the same for a window already shown alone, and a window the player closed
opens again on such an order.

### Character stats runtime layout

**Observed** in the original screenshot supplied on 2026-10-15 (1920×1080):
the window is about 980×650, titled with the character name, with no derived-statistics
column. Attributes use grey painted uppercase labels, ordered Strength, Toughness,
Dexterity, Perception. Four skill columns use dark standard text and right-aligned
values, with larger red-brown category headings:

| Column | Groups and row order |
| --- | --- |
| 1 | Weapons: Katanas, Sabres, Hackers, Heavy weapons, Blunt, Polearms |
| 2 | Combat: Melee attack, Melee defence, Dodge, Martial arts; Ranged: Turrets, Crossbows, Precision shooting |
| 3 | Thievery: Stealth, Lockpicking, Thievery, Assassination; Athletics: Athletics, Swimming |
| 4 | Sciences: Field medic, Engineer, Robotics, Science; Trades: Weapon smith, Armour smith, Crossbow smith, Labouring, Farming, Cooking |

The skills parchment spans the remaining width; the description parchment spans
the full bottom width. A skill label wider than its place left of the value wraps into a two-line row (Precision
shooting in the reference); Meitou measures each label in its font, so one that fits keeps a single row (#2091).

**Observed** in the supplied references: the bottom left has the stat name,
Stats Affected and Ways To Train headings with bullet rows. The right starts with
a thin Next Level bar and percentage, followed by Description and wrapped prose.
Help text is available from the installed [gettext catalog](../formats/gettext.md).

**Physical effects** (**Verified**, 1.0.68 `FUN_1408b9270` branches matched to `main.pot`, `kenshi/statswindow.cpp`):
the description adds a physical bulk label for Strength (line 429), Weapon smith and Armour smith (433),
a slight muscle definition label for Athletics and Swimming (426), a visible muscle definition label for Dexterity and Martial arts (422),
and a negative visible muscle definition label for Cooking and Science (437).

**Observed** in the original (1.0.68): the description shows the stat whose row (label or value, attribute or skill) is under the pointer, with
no click. It keeps the last stat pointed at once the pointer leaves the rows, and a click pins nothing: pointing at another row shows that one.
The description is empty each time the window opens, until the pointer reaches a row. Meitou: the same; a click on a row still shows it.

**Description scrolling** (**Verified**, decompile of `FUN_1408ba700`, `FUN_1408b9270`, the vtable slots read from 1.0.68 `kenshi_x64.exe`): both
description panels are DatapanelGUIs made with the scroll flag (`CharacterStats_Description_1/2`; the attribute and skill panels without it), so
each shows a vertical bar once its lines pass its bottom (the scroll view of the text panels above), its canvas the bar's width narrower whether the
bar shows or not. Description_1 keeps the constructor's 55 lines a screen; Description_2 is set to 80 (`FUN_1406f62a0` through slot `+0xe0`). The
panels are filled anew only when the stat pointed at differs from the one shown, and a panel filled anew shows its top (its clear, slot `+8`
`FUN_1406fd9a0`, sets the canvas back to the view's size). Meitou (`StatsWindow`, `ScrollBars.DatapanelView`): both panels scroll so, refilled and
back at their tops when the stat changes; the left panel's lines one row each at its 55-a-screen pitch; the arrows 16 pixels and the wheel 50 at the
interface scale.

**Levels and Next Level** (**Verified** decompile): a row's value is `floorf(stat × character vfunc 0x398)` (`FUN_1408aaa10`), the bar and its
`{1,num}%` the fraction `stat - floorf(stat)` (`FUN_1408ab4d0`); both read the raw stat (`FUN_140884ac0` with flag 1, no injury factor). So
the number only rises when the bar fills. No row shows a bonus, a penalty or their sources, and no row has a tooltip (**Verified**: no tooltip in
`Kenshi_StatsWindow.layout` or the row code `FUN_1408b9ef0`; **Observed** in the original 1.0.65 via kh: pointing at Melee attack only fills the
description; the HUD's Attack line shows its tooltip rows). The sources are the HUD stat lines' tooltips
([HUD stats panel](#4-hud-mainbargui)). Meitou UI's window (`MeitouStatsWindow`) adds the effective change beside each level, and a stat with
a HUD line shows that line's tooltip.

**Stats Affected numbers** (**Verified** decompile of `FUN_1408b1250`, one branch per stat; constants from the loader `FUN_14086b2b0`, which writes them as floats from
`0x142133dd0`): the left panel is a DataPanel of label/value rows, `Stats Affected:` and `Ways To Train:` in Main, each row label "-" + the text; most rows have no value.
Values: Strength (1) `Max carry weight:` `{1,num} kg` = (int)(strength × its multiplier `FUN_140338090` + `encumbrance base`), `Strength XP rate (walking):` (int)(`FUN_1408c60c0`
× 100) `%`, `Martial arts damage` (int) the four damage terms of the blow in hand (`FUN_1408868b0` with no target: no kind or race multiplier, the gear's `damage output mult` applies; the weapon's for an armed character despite the label), `Strength XP rate (combat):` (int)(`FUN_1408c5ec0`(stats, w) × 100) `%`, the Athletics XP
function (CharStats `+0x190` clamped at 0, x1.5 when w > 0.8 x the run value V) with w the weapon's `getItemWeightSingle` (item slot `0x248`, `+0x120`; the hand's weapon, else the first of
`hip` / `back`; 0 without), so heavy weapons train at 1.5x (**Verified**, decompile and the KenshiLib slot). Toughness (0x15) `Damage resistance:`
(int)(`FUN_140644770` × 100) `%`, `Martial arts damage`, `Toughness current XP rate:` `{1,num}` of `FUN_1408c5f40`, `Knockout time:` lerp(t, `knockout mult 1`, `knockout mult 99`)
and `Wound deterioration speed:` lerp(t, `degeneration mult 1`, `degeneration mult 99`), both `{x.xx}x` with t = toughness × CharStats `+0x34` / 100 unclamped, `Knockout point:`
(int) `FUN_140643ae0`, label and value Main, `Amount of damage it takes to stagger you:` (int) t × `stumble damage max`. Dexterity (0x12) `Attack speed:` / `Block speed:` CharStats
`+0x188` / `+0x18c` as `{x.xx}`. Dodge (0x20) `Dodge XP rate:` CharStats `+0x190` (the encumbrance factor) × 100 as a float `{1,num}%`. Athletics (0x11) `Max run speed:` (int) the
run value V (`FUN_140883db0`, units per second, no unit), `Current run speed:` (int) CharStats `+0x17c`, `Athletics XP bonus:` (int)(`FUN_1408c5ec0`(stats, `+0x17c`) × 100) `%`.
Swimming (0x17) `Max swim speed:` / `Current swim speed:` (int) `FUN_140883e30` / `FUN_140885eb0`. The other skills, from the effective level L (`FUN_140884ac0`) through `FUN_140889990`: the work rate R = lerp(L/100, 0.5, 1.4) (`FUN_1408852a0`, unclamped) as `{1,num,p=2}x`
for Assassination `Stealthy knock-outs:`, Engineering `Building things:` / `Repairing things:`, Science `Research rate:`, Labouring `Mining:` / `Using machinery:`, Farming
`Harvesting speed:`, Cooking `Cooking:` and the smiths' `Crafting weapons / armour / crossbows / crossbow bolts (speed):`; Medic (9) `First aid skills:` lerp(raw `+0x98`/100, 1, 15) x
`medic speed mult` (constant 0x16, raw Medic with no `FUN_1406457e0` multiplier, **Verified** `FUN_140889990`) as `{1,num,p=2}x`; Turrets (0xb) and Crossbows (0x23) `Accuracy:` and `Rate of fire:` both (int)((L + perception (0x18)) x 0.005 x 100) `%`
(`FUN_140435160`); stat 0x24 `Friendly fire avoidance:` (int)(min(L x 0.015, 1) x 100) `%` (`FUN_140440300`); Farming `Harvesting yield:` (int)(clamp(lerp(L/100, 0.5, 2), 0,
1) x 100) `%` (the farm curve `FUN_1400e40a0` without a farm); Martial Arts `Affects damage` the fists' damage as Strength's; `Weapon quality:` "[" + the name of the
`PLAYER_WEAPONS` `weapon models` entry with the highest v0 above 0 and at or below L, else `913-gamedata.base`'s + "]" (`FUN_1408b0f90`); `Armour quality:` / `Crossbow quality:`
"[" + grade + "]", the quality of tier (int)L (`FUN_14082e6b0`, no critical) named by `FUN_1408aa890` (below 11 Prototype, to 20 Shoddy, 40 Standard, 60 High, 80 Specialist,
else Masterwork), so the tier's name. Precision (0x18), Thieving and Lockpicking rows have no values. Meitou (`HudTips.StatsWindow`, `PlayerInterface.AddStatDescription`): every
value above beside the catalog's rows, matched by label. Robotics (6) has no branch in `FUN_1408b1250` (**Verified**, every compare of the stat read): the original lists neither what it affects nor
how it trains, only its description, and so does Meitou.
Medical body-part labels are larger than the stats body text. Meitou uses 16 em
pixels at 1080 lines for medical labels, arrows and values, centred over the full
bar height; sizing text to the inset datapanel shrinks it.

### Overview window

`ManagementScreen` (constructor `FUN_14049f5b0`, `Kenshi_OverviewWindow.layout`; **Verified**, decompile): the window is as large as the layout's
`position_real` makes it at the screen size (0.451172 x 0.735352 of it), and the constructor places it centred across and 5 % of the screen's height
down, `((int)((screen width - window width) x 0.5), (int)(screen height x 0.05))`, for every tab; at 1920x1080, 866 x 794 at (527, 54). Meitou:
`UiBindings.WindowTop` (`ScreenRouter.BindOverview`). **Observed**: the Kenshi harness runs the game windowed, its render window made 1904x993 before
it grows to 1920x1080 (the game's log of the run), so its frames show the window at the size and place 1904x993 gives it (859 x 730 at (522, 49)),
its frame drawn from x 524 to 1377 and y 50 to 773; Meitou run at 1904x993 draws the window's edges on the same pixels.

### Map

MapScreen (ctor `140490210`) in the Overview's MAP tab: `MapImage` (`GUI_Map.dds`) on a 4096² `MapScrollView` canvas. **Verified** by reading the
decompile unless marked; Meitou's adapter is `WorldMap`. Zoomed out, the original shows no scroll bars (**Observed**, vanilla screenshot). Meitou pans the map itself and never shows them: the client takes the bars' room.

- **Projection:** the image spans world X and Z −147456…147456, world (0, 0) at its centre, +X right, **+Z down** (`14048cf70`; also checked by drawing
  the placed towns on `GUI_Map.dds`: Shark lands in the swamp, Stoat in the Great Desert, Mongrel on the Fog Islands).
- **Mouse:** left or middle press pans with the `hand` cursor, no threshold; release ends it. Right press does nothing; right **release** inside the view
  orders the selection to move (task 0x1d, the shared order dispatcher `1407f9e20`) to the point under the cursor, clamped to the image, Y = max(terrain,
  100). Shift is read but not used (no queueing); a town marker takes clicks like the map under it. Extra selected characters get a random offset
  rand·√(60·count)+5 around the point (Meitou: `Formation.Scatter`, see [ui-input](ui-input.md)).
- **Zoom:** scale = on-screen pixels per canvas pixel, from fit-the-whole-map (min(view w, h)/4096, the start) to 1.5 × UI scale. Buttons add or
  subtract the least scale about the centre; the wheel adds 0.000625 per wheel unit (0.075 a notch) about the cursor. Zoom level 0 below 0.4 × UI
  scale, 1 up to 0.75 ×, else 2. Markers keep their pixel size. Opening the map and the centre button centre on the camera focus.
- **Colours** (`kenshi_colours.xml`): MarkerAlly `#5cb473`, Neutral `#dfdfdf`, Enemy `#e65139`, Player `#8dcdff`, Movement `#79b44b`; PlayerSelected
  (0.652, 0.903, 1.0) is built in. Player faction: Player (Selected when selected); else Ally, Enemy (relation below −30 or a faction flag), Neutral (`14048f320`).
- **Camera marker:** `Camera` group, colour Player, every frame at the camera focus, turned by the angle between the level view direction and −Z
  (negative towards −X). Size 32 × 32 from the layout (**Observed**).
- **Characters:** `Character` group × UI scale, centred, every 1 s (`140498e40`), hidden at zoom level 0: the player's characters, and one
  marker per tracked platoon at the platoon's position. The tracked set (MapScreen +0x140, emptied on a new game or load) is filled by
  `CampaignInstance` slot 1 (`1409c3a30`: the leader platoon and every platoon of the campaign; run at the start, at each join `1409c4720` and
  at load `1409c9dc0`, whatever the target) and by `AIPackage` slot 15 (`140285ac0`, called from the package setups: the package's platoon,
  with its signal, when one of its three target hands belongs to the player's faction). Nothing was found removing an entry: a marker goes
  when its platoon does. Colour (`14048f320`): a platoon registered with signal 15 or 33 is Ally, then the ally / enemy tests against the
  player, then the faction's relation. **Verified** by reading the decompile. Meitou (`MapSquads`, `WorldSnapshot.MapSquads`): every platoon
  with a campaign, at its leader or its stand-in's place, in its faction's colour, and every squad under a contract whose mission target is a
  player character, as Ally. Downed or dead get nothing special (**Observed**). On a server the host's and the admins' maps also show the other clans' characters
  (**Engine**, [replication](../replication.md#host-and-join) "Host's map"). **Engine** in multiplayer: another human faction's characters the snapshot
  holds take the viewer's standing to that faction (Enemy at war); the viewer's faction's characters another seat selected, or in a squad delegated
  to other players without the viewer, take Meitou's Member colour `#f2cc3d` (the legend's `Member`, multiplayer only).
- **Movement marker:** only after a map right click: at the order point, bottom-centre anchored, colour Movement, for 3 s of real time; opening the map
  hides it.
- **Towns** (`140491700`, `14048e230`): every placed TOWN except type 8 (NestMarker) and 10, only when its state is `discovered`. Group by type: Outpost
  (also Military, Prison), Town, Village, Ruin (Ruins), Workcamp (SlaveCamp), SmallPlace (POI). Levels shown: Town and recently discovered ones always,
  types 1 and 3–7 from level 1, POI at level 2 (slot 112 `14048bcb0`). A town whose faction is the player's (+0x250) shows at every level and takes its group from
  its [town level](factions-squads-towns.md#campaigns) (+0x388) instead: 1 Village, 2 Outpost, 3 Town, any other SmallPlace (Town slot 111
  `14048d970`, its jump table read from the exe; **Verified**); its marker is made again at every refresh (`140491700`), so it follows the level.
  Size (`14048fd10`, by the TOWN's type, not the group): group size × UI scale × 0.5 at level 0; type Town × 0.75 / 1.0 at levels 1 / 2, others × 0.85.
  Explored: faction colour and the name; unexplored: Neutral and `unexplored name` (the name when empty). Label: `Kenshi_StandardFont_Medium`, black
  shadow, the marker's colour, centred round(3.2 × UI scale) below the icon, none at level 0. A `recently discovered` one gets a `NewDiscovered` child
  icon that fills its own (0, 0, 1 × 1, `Align::Stretch`) in `Colour::Green` (`14048e5b2`–`14048e71c`, **Verified**); closing the Overview on the map clears the flag (`14049c210`). Player outposts are towns of
  the same list (TownList slot 5 returns its base container's objects of the type, then the nest list; slot 2, which `FUN_140934e10` calls,
  puts a `Town` (slot `0x268` `isTown`) in the base container, a nest in the nest list via `FUN_14092d4b0`; the base container's own pick is not read,
  **Observed**), made `discovered` and `explored`, so they show from their creation in the Player colour with their name, the marker of their level
  (a new outpost's 0: SmallPlace). Meitou: `WorldSnapshot.Outposts` (`OutpostSnapshot.Level`; a placed town of the player's faction takes its twin's).
- **Camps and nests:** a TOWN of type 0 is a `Nest` object (factory `140581770`), made by the area spawner (`1408f7310`) from the BIOME_GROUP `nests`
  (Meitou: the wild nests, [factions-squads-towns.md](factions-squads-towns.md) 6.3). Group "Nest" when the TOWN's faction is `not real`, else "Camp"
  (`14004bc6d`). Shown only when discovered and a player character is within √10616832 ≈ 3258; always level 2 (recently discovered does not lower it),
  × 0.85 (× 0.5 at level 0), no label, faction colour when explored. The marker goes when the nest does (Meitou keeps it: its nests are not destroyed).
  Saved as GAMESTATE_TOWN with `is nest` (`1403709d0`); the original's town loaders skip those. Meitou writes its own with `instance`
  `meitou-nest:<wild site>:<TOWN id>` and reads them back; the place is filled in when the nest next loads.
- **Discovery** (`FUN_14092f6b0`): once a second of real time (the unscaled frame time adds into `DAT_142135448`, reset after a run; **Verified**), not while paused (`FUN_140787940`), and only with player characters. Meitou: `PopulationSystem.TickDiscover` adds `TickSeconds / World.PhysicsSpeed` per tick (the host's speed; a pause runs no tick). Viewers: the
  player's characters and the camera focus, the camera only inside the zone grid (kept within 2250 of the nearest character, `FUN_1406ae990`; Meitou: the focus too, pulled in to 2250 of the nearest character by `AddFocusViewer`, its camera being unclamped). An explored town is skipped (vfunc 0x340 reads the `explored` byte at +0x181, `FUN_14092f6b0`:317-319, **Verified**). A viewer counts only for towns filed under its [zone](../formats/terrain.md#world-coordinates)
  (`FUN_1409b2d90`) or the eight round it. Filing: a town's own zone when it joins the town list (`FUN_14092d690` → `FUN_140929d40`); on a new game,
  load or import also the zones its level GAMESTATE_TOWN records list ([keys](../formats/zones.md#placement-keys); `FUN_14036efd0`), inside the grid
  and with both keys (a count below 1 lists none), a record stopping once the town has 6, none from a record with one more than 2 zones from the
  town's own; nests (placed TOWN type 0 too) only their own. Meitou (`TownSite.Coverage`): the first 6 of a town's records merged, none when one is
  too far; no base-game town differs (**Observed**). Each town not yet explored except type 8 (NestMarker): a viewer closer than 400 units (XZ) sets
  `discovered` and `explored`; else, not yet discovered, one closer than 8500 (17000 for type Town, halved for Nest and Ruins) sets `discovered` with
  the message "Discovered {1}" (its `unexplored name`), none for
  nests. The new game's messages show after the character editor's CONFIRM (**Observed**, vanilla play); Meitou checks nothing while `PlayerState.InCreation`.
  Meitou checks with the population's zone refresh (every 15 ticks), a camp only after its nest has loaded; flags per placed town
  (`PlayerState.Towns`) and per camp (`PlayerState.Camps`), read and written as the GAMESTATE_TOWN bools.
- **Map items** (MAP_ITEM: `towns` with v0 = how many of that TOWN, 0 all, v1 = weight; `unlock count`, 0 all): only by right-clicking the item in a
  player character's inventory (`140714a20` → `14075f550`). Candidates per link: the placed towns of that record (not types 0, 8, 10) not yet
  discovered, v0 of them at random when 0 < v0 < their number; then `unlock count` weighted draws by v1 without repeats, or all when it is 0 or not
  below the candidates (`14075e980`). Each gets `discovered` and `recently discovered` (not `explored`); "{1,num} location(s) added to the map." and the
  item is used up; with none: "You already know all these locations, no new information can be learned." and it stays. Never camps or nests. Its
  tooltip (`1407b4e50`) runs the same pick: "[Right-click to learn new map locations]", "Towns:" and the names (a count for repeats), or "[Location
  already known]". The original seeds the draws from the item instance; Meitou from the world seed and the MAP_ITEM record. Multiplayer's
  [Learn in place](loot-recovery.md#learn-in-place) reads a map in any window and keeps it; a faction reads each MAP_ITEM there once, every copy
  of it (read again, it reveals nothing and its tooltip says "[Location already known]"), as a learned blueprint, where the original's map is
  used up by its read.
- **Tooltip** (`14048fd10`, `140922e60`, `1408f9c50`; [Tooltips](#tooltips), type 4): only an explored town or camp, in the Overview's `ToolTip` (`Kenshi_GenericTextBoxSkin`): the name (`#492620`), "Faction:" (`#492620`) and faction name, "Relations:" and the player faction's relation, then five population rows (`FUN_1408f9c50`, **Verified**): "Residents max:" (`{pop}/{popd}`, or `???/???` before `started`), "Actual Num Residents:" (pool 1 living/kept count `FUN_1408f6a40`, or `???` before `started`), "Roaming currentMax/desiredMax:" (`{(int)pop2}/{popd2}`), "Roaming Population:" (pool 2 living/kept count), and "Num Roaming Squads:" (pool 2 platoon count); when `ded` is set, the first three rows' values become upper-case `tr("Dead")` in `#59231a`. For towns (type `0xd`, not nests `0x55`): "Residents:" (`#492620`) with a `-<faction>` line per resident faction (`Town + 0xe8`, filled by building housing `FUN_14092e4b0` / `FUN_14057f820`, bar squads `FUN_1409fcd20` and player-owned houses `FUN_14059bbd0`), and when the town has hostile occupiers (`Town + 0x128`), "Hostile Occupiers:" (`#59231a`) with a `-<squad>` line per occupier (`???` for an unresolved handle). Meitou publishes all of these once a second (`MapPlacePopulations`, `WorldSnapshot.MapPlacePopulations`) and renders them in both Faithful and Meitou UI (`WorldMap.PlaceTooltip`).
- **Roads:** `1404931d0` would draw the level's road network (`4-roadlist`) as polylines (hidden roads `#a0a0a0`), but its only caller `1404939f0` is
  never referenced in the exe: the base game shows no roads (**Verified**, xrefs and a raw pointer scan). Meitou draws them with its Roads option on
  (off at start). In the Faithful interface they are one control (`UiPainter.MapRoadsType`) whose segments (about 7,000 on the whole map) go straight
  to the overlay: the open map is arranged every frame.

### Faction tab

Overview tab 1 (`FactionTab`), class `FactionsScreen` (RTTI; constructor `FUN_140493fe0`, update `FUN_140499960`). **Observed** (decompile, 2026-10-23)
unless marked; Meitou: `FactionWindow`.
- Captions: `lbFactionName` "Faction name", `lbFactionInfo` "Information". `FactionNameText` (EditBox) holds the player faction's name (PlayerInterface+8).
  Accept or losing the key focus renames (`FUN_1404923d0`): a new name that no faction has yet (`FUN_1402e7950`) is written, exactly as typed (no trim), to PlayerInterface+8 and the
  player faction's name (+0x1a8); a taken one shows the message box "Faction Name" / "This faction name already exists" and the box reverts. While the box
  has the key focus the hotkeys are off (`DAT_142133440` = 0, back to 1 on focus loss).
- `RelationsPanel` (ScrollView): one `Kenshi_FactionRelationsLine.layout` per faction (constructor `FUN_140491f60`: `FactionName` the faction's name,
  `FactionValue`, `LeftBar` Hurt skin, `RightBar` LifeBar skin), made once per faction of the player faction's relation map (Faction +0x78 →
  FactionRelations +0x20; its own entry left out, `FUN_1406b2830`) that the player has met (`FUN_1407f4ac0`,
  [factions met](factions-squads-towns.md#36-factions-met)), is not `not real` (Faction +0x1d0, `FUN_1407fe270`) and is not the record
  `GENERATION_TEMPLATE_FACTION` (**Verified**: the string id of a FACTION in `gamedata.base`, named "generation template"). Every 2 s of real time
  (+0x58) the values refresh; new lines are sorted by faction name (insertion sort, comparator `FUN_1409b3cd0`) and stacked
  with 3 × a UI scale (`DAT_1421337ec`) between them, each the canvas's width (the view less its vertical bar). A line (`FUN_140499630`): the number
  int(relation) in BadBright below -30, `#a8b774` above 60, else Main; below 0 the left bar's width is its layout width × -relation / 100, kept
  right-aligned at the middle, above 0 the right bar's × relation / 100 from the middle (the other bar zero). The wheel over a line scrolls the panel.
- `FactionInfoPanel` holds a DatapanelGUI ("mfactioninfo", `FUN_140494720`): `---Active Contracts---` (#444444), then the contract rows (`FUN_1404927f0`), which first clear the
  panel (its vfunc +8), so the heading never shows (**Observed** in a base screenshot: the panel starts with Upcoming Events); then `---Upcoming Events---` (#444444) and the events (`FUN_1407f2ef0`). **Verified** by decompile unless marked; class and field names KenshiLib 1ce4a16 (**Observed**).
  - **Contracts** are AI packages of characters: a package that involves a player character registers (its character's hand, package id) in a static list (`FUN_140285ac0`).
    Per entry, in list order: the character must still exist and run that package, else the entry is dropped; the package's `getGUIData` (vtable +0x70) writes the rows, and false drops
    the entry. Only `Contract_HiredAlly` (`FUN_140294f40`: hired bodyguards) and `Contract_DefendPlayerBase` / `Campaign_DefendPlayerBase` (`FUN_1402953f0`) write rows: a heading
    "Bodyguard Contract" / "Base Defence Contract" in `#492620` with the hired character's faction name (**Observed**: name at +0x1a8 of what its vfunc +0x58 returns); "-Protecting:" and the name of what it protects when that resolves (the bodyguard's mission target; the base defender's mission town, `FUN_1402953f0` reading the package's +0x8, **Verified**); "-Expires in:"
    and the time to the contract's expiry as below, both in `#afa68b`. A "Manage Contract" button keyed "Renew" is added when the package's `wantsRenewButton` (+0x80) is true, which no
    1.0.68 class returns (all `xor al,al`), so no row has it. Each entry ends with a `-----------` rule.
  - **Upcoming Events** (with the player-only flag set): for each faction of the list at `DAT_1421345b8`, its `FactionWarMgr` (`FUN_1407ac9c0`). When it has active campaigns or
    queued campaign requests: a heading `#afa68b` `-{faction name}-`. Per active campaign whose target faction is a player faction (`isPlayer`) and whose phase is not 2 RETREATING or 3
    VICTORY: the campaign's `display name` (CampaignInstance slot 8, `FUN_1409d4af0`; "" when unset, never the record's name) in `#492620`, then `Target:` with `#afa68b` {target faction name}`- `{target's name, or `???` when it does not resolve}, then a spacer. Per queued request
    (the player filter is not applied here): its campaign's `display name` and the time until it starts, both `#444444`. Times (`TimeOfDay::getTotalTimeString` `FUN_1407a6940`):
    negative `Expired`, above 24 h `{1,num} Days, {2,num}hrs`, above 1 h `{1,num}hrs`, else `{1,num} mins`; days `floor(h/24)` with `(uint)h % 24` hours, hours `floor(h)`, minutes `floor(h x 60)` (**Verified**, decompiled `FUN_1407a6940`).
- Meitou: the name box takes typing; accepting it (Enter) or losing the key focus sends `RenameFactionCommand`, which takes a name no other faction of the data has; a taken name opens the original's box instead (`FUN_140742130` with button mask 1, its first button "Ok", `PlayerInterface.MessageBox`), and the simulation still posts "This faction name already exists" for one the UI did not catch (there is no empty-name test in the handler (**Verified**, `FUN_1404923d0` goes from the equal-name test straight to the name lookup), so the original accepts an empty name. Meitou limits names to 64 characters and applies the [naming rules](../launch-options.md)). The name is `PlayerState.FactionName` (null = the data's "Nameless"), saved as the CAMERA `pfaction name`, the player platoons' faction name and read back on load when it differs from the data's; the GAMESTATE_FACTION record's own name is not rewritten. The lines for every faction met but the player's, the `not real` ones and the template, sorted
  ignoring case, rebuilt each frame on the view's Client, line height from the layout's 0.0222 of the screen; the info rows from 0.03 of the panel down: the contracts
  `World.ActiveContracts` (one entry per hired squad whose employer, target or mission town belongs to the viewing faction), the Upcoming Events heading and `PopulationSystem.UpcomingEvents` (Meitou's phase 2 stands for RETREATING and VICTORY; with several human
  factions, queued campaigns aimed at another one and faction headings with nothing under them are left out, engine rule).

### Research tab

Overview tab 2 (`ResearchTab`), part of `ManagementScreen` (constructor `FUN_14049f5b0`, refresh `FUN_140495e00` every 0.5 s while shown). **Verified** by decompile unless marked
(2026-10-27); strings read from the exe. Meitou: `ProductionWindows`; the research rules are in [buildings-production](buildings-production.md#research).
- **Caption**: a tab change sets the window's caption to the tab's name (`FUN_14049bf90`); on this tab `FUN_140494af0` replaces it with "RESEARCH - LEVEL {1,num} (CURRENT RATE:
  {2,num=fix,p=2}x)", the manager's `+0x170` (**Observed**: LEVEL 0 with no bench, so the bench level, not the tech level) and its current rate.
- `ResearchTypeList`: the categories of the available research, alphabetical (**Observed**, base screenshot: Core, Crafting, Defence, Electrics, ...).
- `BlueprintsAvailablePanel` holds a DatapanelGUI of `DataPanelLine_Research` lines (`FUN_1406f9220`, KenshiLib 1ce4a16 name), one per available research of the category, by
  name (**Observed**). A line: a `Kenshi_Button1` frame from 1 % of the panel's width, 98 % wide (less 12 % when it has an X button), 0.97 U tall at 0.15 U down its slot; the name
  from 3 % and the time right-aligned in 94 %; a `Kenshi_LifeBarSkin` bar ("green") from 2 %, 0.2 of the frame down and 0.6 of it tall, progress x 0.88 of the panel wide (`FUN_1406ff560`).
  Name and time in Main when `Research::checkRequirements_andQueue` (`FUN_1408359e0`, cost paid/held and every prerequisite finished or queued) holds and the bench level suffices, else Bad (#59231a); Meitou matches this (`Affordable && !RequirementsUnmet && !BenchTooLow`). At 1080 lines the frame is 29 px on a 35 px pitch
  (**Observed**).
- **Time** (`FUN_140831550`): the research's hours over the current rate (when above 0) x (1 - its progress share), rounded up to at least 1; "<" before it under an hour;
  "{1,num} hr" / "{1,num} hrs"; the description adds " (at 1x rate)" when the rate is 0.
- `ResearchBenchMessage`: "You currently have no research facilities.
- **Description** (`ResearchDescriptionPanel1`, the research text in `...Panel2`), the hovered or clicked research: the name in Title with "lvl {1,num}"; "ETA:" in Title with
  the time; "Needs research bench level {1,num}" in Bad when the bench is too low (`FUN_140830a30`); unpaid (`Research::hasPaidFor`), per `cost` item "Cost:" with
  "{item} x{n}" in Good when the benches hold it (`hasArtifact`), else Bad; paid, "Cost:" with "[Paid]" in Good; "Requirements:" with the first required RESEARCH and a
  label-less line below with the rest, joined by ", " (#444444 finished, Good queued, else Bad; "-" for none); then one line per record of `enable buildings`, `enable weapon type`,
  `enable weapon model`, `enable armour`, `enable item`, `enable crossbow`, `enable backpack`, `enable robotics`, labelled "New Building:", "New Weapon Class:", "New Weapons
  Grade:", "New Armour Type:", "New Items:", "New Crossbows:", "New Backpacks:", "New Robot Limbs:", the name in Good (`FUN_14048ebc0`).
- **Queue drag** (**Verified**, Kenshi 1.0.68, `FUN_1404b13b0`, `FUN_14049f320`, `FUN_1404c8dd0`): drop onto another queue row to move there.
  The drop check tests every queued item's unmet requirements by swapping the two endpoints for the lookup. Each unmet requirement must be found
  before the dependent's original index in that lookup, so a queued research whose unmet requirement is not queued (for example from a loaded save)
  refuses every drop. An accepted drop removes the dragged entry and reinserts it at the target index, keeping its progress. The check tests a swap
  of the two endpoints against the dependents' original indexes, not that move, so it accepts dragging a research ahead of a queued prerequisite;
  every later drop then fails on that queue (#1861). Meitou's Fixes setting:
  [optional fixes](../optional-fixes.md#research-queue-stuck-by-a-missing-prerequisite-1703).
- **Drag look** (**Verified**: the cell is a `wraps::BaseCellView` / `ReorderableListItem` whose draw `FUN_1404bbfe0` reads only the index from MyGUI's
  draw info; the rest is MyGUI's `ItemBox` source): while dragging, a copy of the row (drawn as the row) follows the pointer, held where it was taken, over
  everything; the row stays in place, nothing marks the target, and a refused drop only hides the copy. Meitou: `ProductionWindows.AddQueueDrag`
  (#2049); the queue shows the new order at once.
- `ResearchQueueList` (**Verified**, decompile): an `ItemBox` of `ReorderableListItem<TechItemViewData>` cells (`FUN_1404c72d0`, `Kenshi_ItemListItem.layout`): a
  `Kenshi_Button1` frame over 0.9 of the cell, `ItemName` (the research's name, left), `ItemValue` (its time left, `getValue` = `FUN_140831550` as above,
  right-aligned), `Progress` (`Kenshi_LifeBarSkin`) and `RemoveButton` ("X" in red, 0.9 to 1 of the cell). Each draw (`FUN_1404bbfe0`) cuts the name short of the
  time's text and sets the bar's width to the share done times `ItemValue`'s width. The X takes the research off the queue (`researchRemoved`).
- Meitou: a click on a blueprint queues it; a queue row draws as above (`ResearchQueueRow`), its X takes it off, and a drag between queue rows reorders them. The blueprint lines scroll as the Craft tab's ITEMS do (below): bar, arrows, track, thumb and the wheel, a line per notch (#1773). The description lines use the DatapanelGUI row geometry,
  and the DESCRIPTION captions are inset 8 px at 1080 (engine choice).

### Craft tab

Overview tab 3 (`CraftingQueue`, constructor `FUN_1402bf0f0`; Meitou: `ProductionWindows`; the rules are in [buildings-production](buildings-production.md#crafting)). STATIONS
(`CraftingStationsList`, filled by `FUN_1402bed80`) lists every loaded building of functionality 6 (crafting) whose faction is the player's or an ally of it
(`FUN_140a00690` over all towns with the player's faction, `FUN_1406b2630`: the same faction or relation 50 or more), each by its name (**Verified**,
decompile); a town bench of any other faction is not listed. Meitou: `ProductionSystem.CraftStationsView` (#1445). ITEMS (`QueueItemsPanel`) is a DatapanelGUI filled by `FUN_1402be110` (its rows through `FUN_1406ff780`, the empty list's line through `FUN_1406fe9f0`); its ScrollView is `Kenshi_ScrollViewEmpty` (`FUN_1406fb740`), whose `VScroll` is 20 wide at the right, shown once a line passes the bottom ([characters](../characters.md), `FUN_1406fd4e0`) (**Verified**, decompile and `kenshi_templates.xml`). Meitou: `ScrollBars.DatapanelView` draws that bar while the rows overflow, narrows them by it, and scrolls them a row with its arrows and the wheel, a page with its track and by its thumb (#1773). A layout with a
`QueuePanel` (older ones, e.g. the Dark UI mod's, which have no `CraftQueue`) gets a `CraftQueue` ItemBox created inside it, skin `Kenshi_ItemBoxEmpty`, align
stretch; the research tab does the same with `ResearchQueueList` in `ResearchQueuePanel` (`FUN_14049f5b0`) (**Verified**, decompile; Meitou: `QueueBox`, #463). The skin `Kenshi_ItemBoxEmpty` (`gui/templates/kenshi_templates.xml`) gives the box a `VScroll` 15 wide (`Kenshi_ScrollBarV`), so a queue taller than the box scrolls (**Observed**, the template); Meitou: `QueueView` draws that bar when the queue overflows and scrolls the rows with its arrows, track, thumb and the wheel (#1224). ITEMS (`QueueItemsPanel`, filled by `FUN_1402be110`, **Verified**, decompile) is a DatapanelGUI line per entry of the bench's list ([Crafting](buildings-production.md#crafting)) in the order below, or "No items available to craft. You need to buy blueprints or research new items to craft them here" when empty.
- **ITEMS order** (`FUN_1402bbd20`, **Verified**, decompile): the weapons first, then the `item crafts`, `armour crafts`, `crossbow crafts`,
  `backpack crafts` and `robotics crafts`, each of these in its list's order (disassembly of `FUN_1402ca390`: the outer loop runs over the bench's
  list, an entry kept when the research manager's unlocked records hold its string id); each research-unlocked WEAPON type with its listed models
  ([Crafting](buildings-production.md#crafting)) best first, so "Flesh Cleaver, Edge Type 1", "Flesh Cleaver, Mk III", "Flesh Cleaver, Catun No.3",
  "Flesh Cleaver, Refitted Blade", then the next type. The weapon types come in the order of the research manager's unlocked list, which
  `FUN_1408333b0` fills by walking a boost unordered set keyed on the records' addresses (`FUN_1400a2a20` hashes the pointer), so their order follows
  where the records sit in memory and no data gives it (**Observed**: one run of the original, all research done, listed Flesh Cleaver, Horse
  Chopper and Longsword first). Meitou (`ProductionSystem.BuildCraftOptions`): the same blocks, list order and model order, the weapon types by name.
- **ITEMS lines** (**Verified**, decompile): each a `DataPanelLine_Research` (`FUN_1406ff780` -> `FUN_1406ff560` -> `FUN_140708490`, widgets
  `FUN_1406f9220`, as the research tab's blueprints): a `Kenshi_Button1` frame from 1 % of the canvas width W, 98 % wide, the name from 3 % (no value,
  no bar); W is the panel's width less the VScroll's 20 whether the bar shows or not (the scroll flag, Text panel lines across above). The panel holds 34 lines per screen height (`FUN_1402bf0f0` calls slot 28 with 34), so U = 0.94 / (int)(34 x H / screen height) x H, H the
  panel's height; a frame's top is (int)(the line's top + 0.15 U) and it is (int)(0.97 U) tall. These lines are not plain text, so `FUN_1406fd4e0`
  clears the panel's fixed spacing and `FUN_1406f7cb0` stands each line on the bottom of the one before, the first 0.03 H down: the frames are
  0.97 U tall on a 1.12 U pitch, and the ScrollView's canvas ends at the last frame's bottom. **Observed**: frames of the original laid out at
  1904x993 (see [Overview window](#overview-window)) show 26 px frames on a 30 px pitch from x 799 to 1020, and Meitou at 1904x993 draws them on the
  same columns and pitch, 1 px lower, as its ITEMS panel's top stands 1 px lower (y 145 against 144). Meitou (`ProductionWindows.CraftLines`, `ResearchLine`): a line the panel's edge cuts is drawn cut, as the original's, and takes no
  click; the wheel and the bar scroll the lines.

In Meitou, dragging a Craft queue row onto another row moves the job to that position, including while paused (#2117).
The job keeps its progress. If the first job changes, the bench switches its input sections to that recipe.
A drop is ignored if jobs were added, removed or reordered during the drag, including an identical recipe finishing and repeating.

`CraftQueue` is an
ItemBox of the bench's queue (building `+0x498` deque, filled by `FUN_1402b5ca0`, the ITEMS click `FUN_1402b9770` and the save loader); its tooltip callback `FUN_1402be650` sets the hovered index
and calls `FUN_1402bcf60`, which writes into `QueueDescriptionPanel2` (the ingredients and the item's own tooltip rows come from `FUN_1402b6b40`, Panel 1 and 2). A hovered ITEMS row
has a different description, `FUN_1402b79b0` (`mouseOverCraftList`, **Verified**, decompile 2026-11-24). It is the row's mouse-move handler
(`FUN_1402be110` binds it), and nothing clears it when the pointer leaves: the last hovered row's description stays until another row is
hovered or a queued craft's replaces it. Meitou: hovering a row focuses it (`ProductionWindows.HoverCraftRow`), hovering a queued craft drops
the focus, in both UI modes (#2950).
- It makes the item the row crafts with the item factory (`FUN_140580750`): armour at the quality `FUN_14082e6b0` gives level 40 with no critical (Standard),
  everything else at 0; a weapon of the row's model (user strings `id` / `id2`, the `PLAYER_WEAPONS` manufacturer). Panel 2 gets `Estimated Craft Time:` (the
  item's hours, vfunc `0x328`, truncated; "{1,num} hr" / "{1,num} hrs"), then for armour (type 3) `-Materials Cost:` (`FUN_1402b7800`: `total coverage` x 0.01)
  and `-Fabrics Cost:` (that x `fabrics amount`), for a weapon (type 2) `-Materials Costs:` (`material cost`). `FUN_1402b6b40` (item, true) then writes the
  item's first tooltip rows (vfunc `0x278`; armour and type 15 drop the fourth) and an `Ingredients` row listing each ingredient " x{1,num}"
  (v0/100; the bench's `consumes` at v1/100 when a bench is known and it overrides ingredients or the item has none; no armour scaling, so armour
  with `ingredients` lists v0/100 though it is charged `total coverage`/100, **Verified**, decompile) to Panel 1 and, unless the item is a weapon,
  its second tooltip rows (vfunc `0x280`) to Panel 2; the item is then destroyed. No smith rows.
- Meitou (`ProductionWindows.OptionDescription`, the product from `CraftOptionView.Product`): Panel 1 takes the item tooltip's rows up to its weight, the
  row's level and the inputs one per line; Panel 2 the rest of the tooltip without its paragraphs. Meitou's additions: while the bench has a smith,
  armour, crossbows and robotic limbs show at the quality he makes (with his `-Predicted Result:` grade), and `-Critical Success Chance:` for the row's
  level; a row above the bench's tech level (only researched rows are listed) reads "Needs a bench of tech level {1,num}" in Bad.
- `QueueDescriptionPanel1` and `QueueDescriptionPanel2` are DatapanelGUIs made with the scroll flag, 54 lines a screen (`FUN_1402bf0f0`, **Verified**, disassembly), so
  they scroll as ITEMS does; the research tab's `ResearchDescriptionPanel1` and `ResearchDescriptionPanel2` are made without it (`FUN_14049f5b0`,
  **Verified**, disassembly), 54 lines a screen too, and do not. Meitou (`CraftDescriptionLines`): the lines lie across the panel less the bar's 20 pixels; once they pass the bottom
  the bar shows, its arrows 16 px, its track a page, its thumb, and the wheel 50 px over the panel; another craft's description starts at its top (#4842).
- **Queue entry description** (`FUN_1402bcf60`, **Verified** unless marked): `State:` "In production..." and, by the bench's status (building `+0x468`), a second `State:` row in Bad: 0 "Out of resources",
  1 "Output full", 3 "Upgrade required" (any other status adds none). An entry whose bench hand (entry `+0x18`, copied from the building in `FUN_1402b5ca0`) is null reads `State:`
  "Not assigned to a craft bench" in Bad instead and skips the status row; Meitou's entries always have a bench, so it never shows. Status 3 is set by `FUN_1402b5680` for an empty queue, or for a
  zero work factor (slot 109) when the town has no power surplus; `FUN_1402b51c0` returns it to 2 once `+0x3c0` is above 0 (**Observed**; Meitou's `Machine.Status` is 0 / 1 / 2 only, so 3 never shows).
- `ETA:` (a bar row filled by the entry's progress, `FUN_1406ff250`; Meitou draws no bar): item hours (vfunc `0x328`) x (1 - progress, entry `+0xc`), divided by entry `+0x30` when above 0, as
  (int)(x x 10) / 10 hours, "{1,num} hr" / "{1,num} hrs" by the whole part, "<" before it at 0. `+0x30` is set by `FUN_1402beb30` from the tick's work and zeroed at the start of each operator tick
  (`FUN_1402b5a40`).
- Only when the bench has an operator (the hand at building `+0x4d0`, written by every operator's tick and never cleared, so the last one; Meitou: `Machine.Smith`, derived, not saved): `-Current Smith:`
  name + " (skill: {1,num}{2})" with the effective level of the bench's stat (`FUN_140884ac0`, as the Current Skill line) and, when the stat multiplier with all six terms (`FUN_140884060`:
  (int)((1 - m) x 100)) is not 0, {2} = Bad " (" + {1,num=fix,p=0} of the negated value + ")" and then the Secondary colour. Without an operator the function ends after `ETA:`.
- The rest by the item's class (vfunc `0x2e8` Weapon and Crossbow, `0x2e0` Armour, `0x2d8` Crossbow only; Robotic limbs (`RobotLimbItem`), backpacks and plain items answer none: **Verified**, vtables):
  Armour and Crossbow (`0x2e0` or `0x2d8`): `-Predicted Result:` the grade name (`FUN_1402b5f90`: below 11 Prototype, to 20 Shoddy, 40 Standard, 60 High, 80 Specialist, above Masterwork) of the quality
  `FUN_14082e6b0` gives the smith's int level with no critical (tier from 20 / 40 / 60 / 80, quality 5 / 20 / 40 / 60 / 80 / 95), coloured by `FUN_140162350` of the quality. A Weapon (only `0x2e8`):
  `-Material Costs:` the weapon record's `material cost`, then `-Predicted Result:` the model name of `FUN_1402bb020` (the best model of the player-weapons maker at or below the smith's level and the
  queued weapon's level that the bench lists and research enabled; the default model otherwise), in Main, or Bad when it is not the queued model. Meitou takes the model from
  `ProductionSystem.WeaponModel` (the craft's own pick, so the prediction is what a craft without a critical makes).
  `-Critical Success Chance:` for Weapon, Armour and Crossbow: `FUN_1402b5900` of the **first** queued craft (whichever entry is hovered) x 100, truncated and clamped to 0..100, "{1,num}%".
- Meitou: the rows go to `QueueDescriptionPanel2` and a name and ingredient list to Panel 1; the smith's level comes from `World.EffectiveSkill` (the Current Skill total), while the craft itself still rolls
  with the stat x its default multiplier (`ProductionSystem.CraftStep`).

Crafted names (**Verified**, decompile, and frames of the original with a Weapon Smith III crafting a Flesh Cleaver of the Refitted Blade model): an
item's name (slot 1 `FUN_1400d3ce0`) is the one its record had when it was made (`RootObjectBase` constructor `FUN_140594580`), and a weapon's record
(slot 3 `FUN_1400d1d70`) is its WEAPON type: the item factory `FUN_140580750` builds it on the type with the manufacturer and model beside it
(`FUN_140898ae0`), so a weapon is named by its type alone ("Flesh Cleaver"; the tooltip's title is that name). The ITEMS rows (`FUN_1402be110`) and the
queue entry's text (entry `+0x38`, written by `FUN_1402b5ca0`, drawn by `FUN_1402cc960`) add `, ` and the model's name for a weapon ("Flesh Cleaver,
Refitted Blade"); the bench's `Crafting:` line, `CraftingName`, `OutputText` and the DESCRIPTION title show the type alone. Armour, crossbows and other items
show their record's name everywhere. Meitou: `CraftBench.RowName` for the rows, `CraftRecipe.ItemName` for the rest.

### Squads tab

Overview tab 4 (`SquadsTab`), class `SquadManagementScreen` (RTTI; constructor `FUN_14049b7c0`, box `FUN_1404a15c0`). **Observed** (decompile, 2026-10-19)
unless marked; Meitou: `SquadPanel`, commands in `SquadManagement`.
- `SquadsPanel` lists one `Kenshi_SquadBox.layout` per player squad, in the faction's platoon order (+0x210/+0x218; a platoon's place is its +0x1f2, saved
  as `squad index`), each the list's width less a scroll bar (`Kenshi_ScrollBarV` width, else 17 × UI scale) and 0.28 of its height. Box parts:
  `SquadNameText` (editable, at most 32 characters; the text goes into the platoon's record name), `SquadSizeText` "{1,num}/{2,num}" against
  `max squad size` (Meitou: Bad), `SquadRemoveButton`, `PortraitsPanel` with a
  `Kenshi_SquadsPanel_PortraitCharacter` cell per member: cells keep their size, as many to a row as fit, filled in rows, and a box whose rows
  do not fit gets a scroll bar inside it (**Observed**, 1.0.68 at 1680 x 1050: a squad of 25 showed rows of 9, 9 and 7 with the box's scroll
  bar; Meitou scrolls a row a wheel step). `FactionSizeText`: Meitou shows the faction's count
  against `max faction size`, on a server against the server's cap for the faction ([simulation](../simulation.md), "Caps").
- The constructors pass the translated captions through a locale transform taken to be upper-casing (the box's "Delete" matches its layout's "DELETE"; not seen in a run): `NewSquadButton` "ADD SQUAD", `lbSquadsDismiss` "DISMISS" (the layout's
  "NEW SQUAD" / "DRAG HERE TO DISMISS" are replaced).
- ADD SQUAD (`FUN_140491b50`): below `max squads` boxes a new empty platoon of "blank squad" at the player interface's node position (`FUN_1407f4910`; Meitou:
  the camera's focus), else "Maximum number of squads reached.". DELETE (`FUN_140491d20`): "The squad needs to be empty before it can be removed.";
  the last squad: "You must have at least one squad.".
- Portrait drop (`FUN_14049b050`, accept test `FUN_14048caf0`; Shift = `DAT_142133449`): into another squad only below `max squad size` unless Shift is held;
  on a member with Shift the two swap places (`FUN_140792e60` within a squad); otherwise the character goes in at that place, at the end on empty space
  (`FUN_140796620`). The squad's first member is its leader (role 2; whoever led before gets role 0). **Verified** (`FUN_140796620`, `FUN_140792e60`): a put at
  place k, and a swap of places i and j, set the member type to 0 on every member from k to the end (i to j), so a Squad2 or Slave member dropped there, and those
  shifted behind it, become plain members (place 0 goes to the leader path); removal from the source squad changes no types. A cross-squad swap is two puts in the
  original (**Observed**: the source's member put into the target, the decompile passes no index, so the end is assumed; the target's member put at the source place); Meitou swaps the two places and resets just those. A squad box dropped in the list takes that place
  (`FUN_140493cb0` → `FUN_1407f3440`, which renumbers +0x1f2).
- Dropped on `DismissCharPanel`: with one character in the faction "Cannot dismiss the only remaining character in the faction." (title "Dismiss
  character"), else "Dismiss character '{1}'?". Yes (`FUN_14048fa30`): deselected, faction `1233-gamedata.base` (Tech Hunters; else `nofac`), a new
  persistent platoon of `5006-squad.mod` ("Wandering Squad") whose AI packages it runs (the factory `FUN_1407f4420`'s third argument 1 is the persistent flag, **Observed**),
  so `saveGame` writes it with every platoon. Meitou saves it as a homeless persistent platoon ([save](../formats/save.md#wild-and-nest-platoons-meitou-mapping)).
  The faction change (Character slot 20 `FUN_1405cbac0` → `FUN_14050a9d0`) empties the goal lists; the job list goes (`FUN_140507280`) and the plan is
  emptied (`FUN_14050d1b0` on `+0x300`); nothing empties the order deque, so its orders stay, the front planned again (**Verified**, `FUN_14048fa30`).
  Recruiting (DA 3 / 18, `FUN_1407ff8b0`) changes the faction through the same vfunc `0xa0` and drops the jobs (`FUN_140507280`): its goals go, its orders stay (**Verified**, `FUN_1407ff8b0`).
- Meitou: for a player who can leave a shared faction the question goes on with what a dismissal does (the character is gone for good, with all it carries) and
  names the Members tab's Leave faction as the way to take characters along (`SquadPanel.AskDismiss`).
- Meitou: a portrait clicked without dragging selects the character (engine choice; Shift toggles, as the squad bar's); a box is dragged by its frame. The installed
  `Kenshi_SquadBox.layout` sets `NeedMouse=false` and `InheritsPick=true` on the cell root (**Observed**). Meitou makes the arranged frame
  pickable beneath its child controls.
- **Observed** (installed `Kenshi_OverviewWindow.layout`, `kenshi_templates.xml`): `DismissCharPanel` expands to a transparent `PanelEmpty` ItemBox;
  its caption has `NeedMouse=false`. Meitou checks the arranged panel's bounds and clip for portrait drops, with the overview as the top hit screen.

## 6. Inventory, trade, dialogue, build

Interface → **Remember window positions** restores manually dragged inventory, bag, loot, trade and machine windows in either HUD.
Positions scale with available space. Pinned groups keep their automatic row layout. **Remember across sessions** saves placements
to the local configuration. **Reset window positions** clears them and arranges open windows again. Both switches start off.

The Meitou HUD's **Inventory slot darkness** blends from normal slots (0%) to recessed slots (100%). The old switch selects the
corresponding endpoint until the slider is adjusted.

- **Rotating an item** (Meitou, optional: Advanced → Item rotation, `UserConfig.RotateItems`, default off; the original has no rotation; after
  ErasmianFolly's GetRotatedIdiot mod): the Rotate item control (`InputAction.RotateItem`, default the middle button, which stays the camera's
  orbit anywhere else) turns the item on the mouse a quarter (`RotateHeld`), else the grid item under the pointer in a character's window, one of the
  player's or the open loot's body (`RotateItem`, which the simulation applies to any character's inventory, as the mod does; `InventoryCommands.Rotate`: at its own cell when the turned footprint is free there, else the nearest
  cell with room, refused when none). A turned item (`ItemInstance.Rotated`) has its footprint's sides swapped and its icon drawn turned
  clockwise; square items do not turn. Only the grids hold turned items (`main` of a character, stock, storage or container, and
  `backpack_content`): any other section sets the item upright, and an item put back from the mouse lies as it did when lifted. Saved as bool
  `meitou rotated` ([save.md](../formats/save.md#zone-files)). In multiplayer the host sets [Item rotation](../native-ui.md) for everyone.
  Turning it off prevents new rotations and leaves saved orientations intact.
- **Holding an item** (**Observed**, Ghidra decompile of `kenshi_x64.exe`; one item on the mouse at a time, `MouseInventory` `FUN_14070e640`):
  - Input: the item sections hook only pressed (`FUN_140716800`) and released (`FUN_1407169a0`); no double click, no inventory keys, no quantity dialog. Shift = `DAT_142133449`,
    Ctrl = `DAT_142133448` (key flags `FUN_14082b010`).
  - While held (**Verified**, `FUN_140713560` keeps the item at `MouseInventory+0x30` and its source section, found by name, at `+0x70`; `FUN_140749160` adds that item to the
    section's sum whenever it is recomputed): the item still weighs on its owner. Meitou: `Inventory.ContentWeight(HeldItem)`.
  - Left press with nothing held (`FUN_1407139a0`): the section must be enabled; for a building's window the [trading range](economy.md#trading-range) ("Out of trading range.",
    `gui_notrade`). Cell = (pointer - grid origin) / cell, clamped. Locked (shackles) items do not lift. In a trade an item flagged equipped on a non-player owner: "That's not for sale.".
    A single unit, or Shift or Ctrl held: the whole stack lifts; otherwise one unit is split off and the rest stays. `Item_Lift`; the grab offset is kept, clamped so the pointer stays at
    least half a cell inside the footprint (`FUN_140713560`).
    Meitou option `SplitStacks` (Advanced page, "Split stacks", on by default, Meitou side of the Faithful / Meitou switch): a press lifts the whole stack, Shift half of it
    (rounded up), Alt (the Highlight key) one unit, Shift + Alt opens the message box ("SPLIT STACK") with a slider from one unit to the whole stack, at half to start (`StackSplitDialog`; TAKE lifts
    that many, the item then stays on the mouse for the next press). `LiftItem.Count` carries the units; right clicks are unchanged.
  - Release, or a press while holding: the target is the window under the pointer, else under the item's centre. Over a window's section: placed; over a window elsewhere: back to its
    origin; over no window: given to a squad portrait or dropped (below). After a swap or a partial place the other item or the rest stays on the mouse for the next press.
  - Place (`FUN_140715560`): the cell is round((item top-left - grid origin) / cell), clamped, then slid left, up and diagonally toward 0,0 until the footprint is inside
    (`FUN_14074bec0`); only a footprint larger than the section fails. Acceptance (`FUN_14074bc30`): a limited section (allowed-item list) takes only its records, a general one anything,
    otherwise the item's attach slot (`Item+0x110`) must be the section's type ("Invalid container type."), whatever the record type (**Verified** by decompile and disassembly): the item's slot is its record's `slot` (`Item::Item` `FUN_14075faf0`; a missing field reads 0; `fcs.def` defaults WEAPON and CROSSBOW 0, ARMOUR 5, CONTAINER and ITEM 7), a crossbow's always 0 (`FUN_140898c90`, though two base CROSSBOWs say 7), a map's (MAP_ITEM, which has no `slot` field) always 7 (the MapItem constructor `FUN_140762520` sets `+0x110` = 7 after `Item::Item`), so no equipment section takes a map and a quick move puts it in the grid; `CharacterHuman::setupInventorySections` (`FUN_14062c4e0`) types `hip` and `back` 0 (Weapon), `head` 3, `armour` 5, `legs` 6, `shirt` 8, `boots` 9, `backpack_attach` 12, `belt` 14 and `main` 7 (general), an animal's `backpack_attach` 12 too (`FUN_14062a130`). In the base data every CONTAINER has slot 12. A bag's inner inventory is never looked at, and every CONTAINER item has one (its constructor `FUN_140763810` always makes it); armour-only sections take ARMOUR; non-general sections with a wearer also check its race before the slot type ("Can't wear that
    item."; `RaceLimiter`, built per item by `FUN_140763150`, **Verified** by decompile: a non-empty `races` list names the only races and `races exclude` is then not read, otherwise `races exclude`
    names the barred ones; `fcs.def` gives both lists to ARMOUR, CONTAINER, ITEM, LIMB_REPLACEMENT, NEST_ITEM, WEAPON and CROSSBOW `races` only. Vanilla shirts (Rag Shirt, Cloth Shirt, Leather Turtleneck...) exclude the 10 Hive and Deadhive races, read with `meitou-tools armour`); a section named `out` refuses everything; a non-empty CONTAINER into a CONTAINER's inventory: "Container cannot be placed here unless it is empty.". Under the footprint: two or
    more items refuse it; none, but the section's item-count cap reached, refuses it (`FUN_14071a6b0`: InventorySection `+0xa8` KenshiLib `itemsLimit`, when above 0, at most the
    section's item count); one item locked (shackles) on either side: "Item is locked in place."; one of the same kind (Item vfunc 0x2a0
    `FUN_14075d510`: same record, company and material, quality not compared; then `FUN_14075d470`, **Verified** by decompile: two items neither of
    which is stolen for its holder (`FUN_14079e550`, strict) join whatever their owners, else both owner hands (`+0x140`) must be equal, `hand`
    slot 1 `FUN_1400cd060`: two null hands, or the same type and all four ids, so goods stolen from two characters never share a stack and a
    stolen unit never joins a clean one; the auto-add `FUN_14074c8b0` and `FUN_140954480` call the same test. **Verified** (harness, 1.0.65,
    Stack, Leather with room left in every stack): a unit stolen from a shop's basket goes to a cell of its own beside the clean stack and,
    dropped on it, swaps; a second unit from the same shop joins the first; a unit from a citizen's chest joins neither and swaps with the
    shop's. Meitou `Inventory.SameStack`) is
    joined with it by the stack join `FUN_14075e220`, whether its stack is full or the item does not stack at all (`stackable` 1) (**Verified** by
    decompile): the two partly used units pool their charges (`+0x118`, max `+0x114`), one unit when the sum is at most one unit's, else a full
    one and the rest; the held item takes the units up to its stack limit at the drop cell, all full when cut there, and the other, with the rest
    and the partly used unit, goes onto the mouse (none left: it is destroyed). Held units past the limit are split off before
    (`FUN_14070f240`): they go back to their origin when the other takes the mouse, else stay on it. So two half-used first aid kits dropped one on the other make one
    full kit. Any other: swapped, the old item on the mouse. Meitou: `HeldItems.Combine`, `InventoryCommands.Join`; in a trade, or for an item
    with a buy-back receipt, a stack of the kind takes what it has room for (a full one nothing) and a kind that does not stack is swapped.
  - Over no window (`FUN_1407136a0`): the squad member whose portrait in the main bar is under the pointer (`MainBarGUI::getPortrait` of a point, `FUN_140413f40`), other than the source owner, is given the item; a character in the world under the pointer is never asked for, so over one, standing or dead, the item falls to the ground (**Verified**, decompile, with its only callers `FUN_140716800` and `FUN_1407169a0`; Meitou #3637, but for an item of the debug menu's Items window, which goes to the character under the pointer) (a live animal's grid takes nothing, [animals](animals.md#pack-animals); Meitou, engine choice as a pick-up: what no grid takes goes into a free slot that takes it, e.g. a 10x1 polearm into `back`; no trade;
    range checked; "No room for that item." or the container message; from a non-player owner "Got caught stealing." may follow); otherwise it is dropped on the ground only from the player's
    own windows or a window of a player-faction owner, else it goes back. The gate is the window's drop flag (+9), which the trade/loot opener (`FUN_1407918a0`) sets
    for the other party only when it is of the player's faction and not dead (**Verified**, decompile). A knocked-out Mercenary Captain's inventory item and equipped sword
    dragged onto the ground go back to his loot window while the looter's own pants drop (**Observed**, original 1.0.65 via KenshiHarness). Meitou, with Drop from loot (Advanced settings, `World.DropFromLoot`, on): an
    open character loot window drops too, after the pickpocket roll as a take, marking the theft and butchering a downed body whose death item is
    dropped (`HeldItems.DropHeldItem`); off, as the game.
    Where it lands (**Verified**, decompile): the window's owner drops it (`RootObject::dropItem`, vfunc `0x38`; so does the way back to its origin, `FUN_14070d860`, when nothing takes it): a building's machine or
    container (`UseableStuff::dropItem` `FUN_14054e630`) at its own origin, at the floor's height under the origin raised 30, plus 1, unrotated,
    so a crop dragged out of a farm lies in the middle of the field. Meitou (`HeldItems.DropSpot`): a building's window (a player's, a town's
    container, seat or work building, a rock, a training dummy) at `ConstructionSystem.ItemSpot` of its origin; a character's, a bag's on the
    ground or a mod's container a little ahead of the character's feet; either turned at random (engine choices).
  - Closing its window (**Verified**, decompile: the window removal `FUN_1406e53d0` returns the held item through `FUN_14070dbd0` when the removed window is `MouseInventory+0x68`, its source): the item goes back to its origin; other open windows do not keep it. **Observed** (#1482, the reporter's video of the original): an item lifted from the inventory goes back when the inventory closes, one lifted from a copper node's window stays on the mouse. Meitou: `InventoryWindows.ValidateInventoryDrag`, the source being any open window showing its owner.
  - Back to origin (`FUN_14070d860`): its old cell if still free, else auto-added to that inventory, else that inventory is arranged and it is tried again, else it is dropped on the ground.
    So in the original an item swapped out of another's full inventory falls free when the window closes. Meitou, with Drop from loot on
    (`HeldItems.FallOut`): that is a take, with its steal roll, theft mark and report, though it falls even when the thief is caught.
    For a live animal the auto-add leaves its shut grid out: Raw Meat swapped out of a pack beast's Garru Backpack and sent back with Esc, its cell now taken, goes into a free
    cell of the bag, though the hidden grid has room (**Observed**, original 1.0.68). Meitou: `HeldItems.ReturnHeldItem` adds with
    the grid shut and arranges only the bag; a non-empty bag goes to the ground rather than inside the worn bag (engine choice) ([animals](animals.md#pack-animals)).
  - Sounds (**Verified**, decompile; all on the GUI object with `Inventory_Items` set from the item, `FUN_14070d230` / `FUN_14075e360`): a lift `Item_Lift` (`FUN_1407139a0`);
    a placement `Item_Drop` (`FUN_140715560`; equipping included; a swap posts no lift); `Sell_Item` instead for any move between a trade pair, buying too; a right-click move `Item_Lift`
    (`FUN_140713d20`; with Shift once), `Sell_Item` in a trade; a ground drop `Character_Drop_Ground`; nothing for giving to a character, a return to the origin, refusals, money becoming
    cats or hovering. `gui_notrade` / `gui_noequip` are posted (out of range, can't afford) but are in no bank. A window made or removed posts `Inventory_Open` / `Inventory_Close`
    (`FUN_1406e6820`, `FUN_1406e53d0`); OPEN BAG posts once more (`FUN_14070e120`). `Inventory_Items`: WEAPON and CROSSBOW by `material` (Weapon_Metal, Weapon_Wood), ARMOUR by
    `material type`, ITEM / CONTAINER / NEST_ITEM / MAP_ITEM by `inventory sound` (0-19), LIMB_REPLACEMENT Robotic_Component.
  - Stack limits (`FUN_14075e090`, `FUN_1407466b0`): 1 for WEAPON, ARMOUR, CONTAINER, MAP_ITEM, CROSSBOW, LIMB_REPLACEMENT; else the record's `stackable` through the section: a limited
    section starts from 1; then max(value, section minimum) x section multiplier.
  - Auto-add (`FUN_14074c8b0`): tops up stacks (Meitou: partial charges combined as on a drop, a split-off part is full units), then the first free spot row by row from the top, left to right, in limit-sized stacks. ARRANGE (`FUN_14070f740`, `General_Click`): every
    section (unless flagged) is emptied and re-added by auto-add (partial stacks merge) in a sorted order, pass 1 by the longest footprint side, pass 2 by area, pass 3 by width, all
    descending; the first pass where everything fits wins, else the old positions are restored. Each window's button arranges only the inventory that window shows (its
    vtable `+0x70`): the pocket window's ARRANGE leaves the worn bag alone and the bag window's leaves the pockets (**Observed**: decompile, and vanilla per #524).
    The handler tests no owner (**Verified**, `FUN_14070f740` decompile). Meitou (engine choice): ARRANGE is enabled in every character window that shows one of the viewer's
    own characters (`InventoryWindows.BindArrangeButton`): the inventory, a pinned one, the loot window and both bags, so a Trade with a squad mate arranges either side (#3030);
    a stranger's or a body's inventory keeps it disabled, as the simulation arranges only the seat's own characters.
  - Loading a saved inventory (`FUN_14074c0e0`, **Verified** by decompile; the INVENTORY_STATE's items in file order): each item is looked up by its `section` name; it goes to its saved `inventory x` / `inventory y`
    only if the section exists and accepts it (`FUN_14074bc30`: an owned section asks the `RaceLimiter`, so a worn item the wearer's race may not wear is refused and auto-added; **Observed** in 1.0.68, #704: a Small Backpack worn by a bonedog loads into its main grid with its contents), the footprint lies inside the section's width and height and `FUN_1407466f0` finds no item of that section overlapping it. Otherwise it is
    auto-added to the inventory (`FUN_140745c80` to `FUN_14074bd20`: the sections that accept it, the backpack's last, each by `FUN_14074c8b0`), and when nothing has room it is not added (lost). No saved
    cell is ever repaired by sliding. A CONTAINER's contents are a second INVENTORY_STATE read the same way into the bag's own grid, so the contents of a bag carried in `main` and of the worn one are
    separate grids that both name their items' section `backpack_content`: a window lists only the worn backpack's (a count of cells from both would overlap), **Verified** on a save
    (Trak: 70 items, 18 of them in the Grand sac carried in `main`, the others in the worn bag; no overlap within a grid, 31 overlapping pairs in the save when both bags' items are listed together).
  - Meitou (`SavedKit.Fill`): the same rules, the rejected items auto-added after the others are placed; `Inventory.Shown` is what the windows list (own items and the worn backpack's contents).
  - Trade: a drag buys or sells in place, asking the fence question as the right click does; the quantity is capped by what the payer can afford (the rest stays on the mouse);
    "You can't afford that." / "The shopkeeper can't afford that." with `gui_notrade` restore the stack; a caught stolen sale: "Got caught selling stolen item." / "Attempted smuggling!".
    Taking from a non-player CAMPING building (`building category`) is not stealing.
  - Drawing: the held item like an inventory cell at pointer + grab offset, its source cell empty. One `WhiteSkin` rectangle on layer `Info`, alpha 0.5, the footprint's size at the snapped
    cell, shown only when the section takes the item and the footprint fits (what is under it is ignored: swaps are legal); no red or green.
  - Meitou (`InventoryWindows`, `Player/HeldItems.cs`): the held item is world state (`PlayerState.Held`, commands `LiftItem`, `PlaceHeld`, `GiveHeld`, `DropHeld`,
    `ReturnHeld`; [simulation](../simulation.md#items-and-eating)). Engine choices: the release places only after the pointer moved at least 5 px since the press (a click keeps the item for the
    next press); right click or Escape puts it back; a stock item goes into a player character's window and such a window's own items onto the stock, the trade passing to that character within 1000 ([simulation](../simulation.md#trade)); give range 1000 (60 for an item out of
    a non-player window) from the window's owner; let go over a squad bar portrait, or a portrait of the Meitou HUD's squad dock, it is given to that member (same range and room rules; its own portrait puts it back). Race limits: `ItemInstance.WearableBy` (an animal only with its race listed). Not built: section item-count caps (no section is known to set one, above), "That's not for sale." (no trader character window),
    CAMPING buildings.
- Item backing (**Verified**: `InventoryIcon`'s constructor FUN_140711200 loads `Kenshi_InventoryItem.layout`, read; and a 1920x1080 frame of the original with a
  Grain Silo selected, whose slot cells under the wheatstraw and strawflour footprints are the `Kenshi_InventorySlotSkin` normal tile's pixels halved, the footprint's outer
  pixel ring untouched): each item is a `PanelEmpty` root the size of its footprint over the grid's cells, with a `Background` `WhiteSkin` of colour 0 0 0 at alpha 0.5
  inset 1 px on every side (1 1 23 23 of 25 x 25, Stretch), so occupied cells are half as bright and free cells show the skin as is; the icon (`ItemImage`) does not
  inherit the alpha. Meitou: `ItemCells.AddItemCell`, the inset one layout pixel at the interface scale, for every inventory, trader and machine grid.
  Empty clothing cells are pale; the red ones in the Wolf reference below are disabled sections (Disabled slots, below).
- **Observed** in the vanilla screenshot supplied on 2026-10-15 (Wolf, Thieves Backpack, Armour King): the character title is the character's name; the bag title is its item name;
  the shop title is the trader's name. The character pockets contain 8 columns by 10 rows of square cells. The bag is left of the character, stock right of it, with an independent
  vertical scrollbar. Equipment icons occupy their cell footprints; empty clothing slots are red, other empty cells pale. Stack counts are plain numbers in the lower-right corner;
  stock prices are not printed over every icon. A white line over a black full-width track (about 3 px at 1080p) along the bottom edge of an item whose maximum charges are above 1 (food,
  medkits, splint kits, robot repair; stacks too, for their partly used unit); it shrinks: its width is charges / maximum (**Observed**, decompile; `ItemInstance.ChargeFraction`). The 2026-10-18
  vanilla trader screenshot (Swamper Barman) shows it full under food stacks. The stack count shows only from 2. The bag has a 10-by-14 grid with a fitted frame and an ARRANGE footer without the generic layout's editor capacity/type fields.
  **Observed** (vanilla screenshot supplied 2026-10-21, Medium Backpack): the bag window sits left of the character window, same top, with no caption buttons; it is married to
  the character window and closed only by OPEN BAG again. Meitou: `MyGuiScreenHost.Follow("bag", "inventory")` (a drag on either moves both; Escape or closing the inventory closes both). Engine choice: OPEN BAG's state is kept per character
  (`InventoryWindows.BagOpen`, not saved), so the bag reopens with that character's inventory or when they are selected again. Advanced → Open bags at once
  (`AutoOpenBags`, a Faithful / Meitou switch, Meitou and on by default): every bag shows until OPEN BAG closes it; Faithful: shut after a load until OPEN BAG is pressed (**Observed**, player report 2026-11-13).
- <a id="limbs-window"></a>**Limbs window** (`LimbsInventoryLayout` `FUN_1401573d0`, `Kenshi_LimbReplacementWindow`; **Verified** in the decompile unless marked; code `InventoryWindows`,
  `ArrangeLimbSlots`, `PlaceLimbsWindow`):
  - LIMBS is enabled once the character has a limb holder (made the first time a limb changes, `FUN_140645690`); it toggles the window (`FUN_14070d1e0`), with `Inventory_Open` / `_Close`.
    Meitou: enabled while a limb is not the original (no limb returns to it). The loot window's LIMBS opens the looted body's limbs window the same way (**Observed** in the original by the owner); Meitou places it
    in the window row and closes it with the loot.
  - Placed (`FUN_1406e4960`) with its right edge on the left edge of the inventory (its bag window when open), top at 5% of the smaller screen side; off the screen it goes to x 0 and
    pushes the inventory and bag right. Opened without a parent: it does not move with the inventory (**Observed**). Closing the inventory closes it (`FUN_1406e53d0`); Meitou also
    closes it when the inventory shows another character (the original's inventory is per character).
  - Slots: sections `left_arm_replace`, `right_arm_replace`, `left_leg_replace`, `right_leg_replace` (`FUN_1400d04d0`), arms 2 x 6 and legs 2 x 7 cells (`FUN_1401534f0`). A slot is
    enabled only for a stump or a replaced limb, else drawn with the skin's `disabled` tile and taking no drop (MyGUI gives it no focus, **Observed**). Each section's type is
    50 + its slot, and it takes only an item of that `slot` (`FUN_14074bc30`): another side's prosthetic gets "Invalid container type." (message 6 of `FUN_14070f7e0` in the drag
    `FUN_140715560`, **Verified** by decompile). The window is mirrored: the left limbs' slots are the right-hand column (**Observed**, the original layout in Meitou, #954). A fitted prosthetic shows its
    icon; a stump's race item never sits in the slot. Labels `-ARMS-` / `-LEGS-`; `figure.png` never changes. The slots are built on open (a limb lost meanwhile shows on reopening,
    **Observed**; Meitou refreshes live).
  The pin button (`Kenshi_PinButtonSkin` in the `Kenshi_WindowCXP` caption, drawn "O"; the skin's `*_checked` states while pinned) keeps the inventory window on the character shown
  when it was pressed, and another squad member's inventory opens in a second window, so several show at once (**Observed** by the owner in the original). Opening uses the next free inventory position (the original manager's rule): selecting
  someone else after pinning opens their inventory after the existing windows; one window per character (**Verified**: the window manager keeps its open windows in a table keyed by the character; toggle_inventory `FUN_140724980` -> `FUN_1406e6f10` closes the window the key already has, the selection hook `FUN_1406e8ff0` raises the existing window and closes the old unpinned one), so selecting a pinned character raises their window and closes the inventory window of the previous lead, and I on a pinned character closes their window; unpinning gives the window back to the selection (closes it when
  the inventory is already open); a pinned window has its own bag window (OPEN BAG; a bag open when pinning stays open beside it) but no limbs window. A pinned window can still be dragged (**Observed** by the owner). A right click moves the item to the other character's window as below; with several open, Meitou picks the one on top (engine choice). The snapshot carries every pinned character's grid (`ShowInventoryCommand`).
  Esc while trading closes the trader and the character's windows in one press, whichever was clicked last (engine choice, as for loot).
  In Meitou, selecting the squad mate already shown in a Trade window hides the linked inventory until another character is selected
  (`TradeWindows.SyncLootSelection`, #3184).
  With a loot or container window open, the inventory window shows its looter while that one is selected, else the lead selected character. The original shows the lead even when another selected member looted (**Observed** by a player, #389); Meitou's choice keeps the looter's items beside the loot (`InventoryWindows.InventoryOwner`). Selecting another character with the window open keeps the target open and shows the new one, and right-click and drag move items both ways between the two, with no reach test (**Observed** in the original 1.0.68: a squad mate's trade window, then another member's portrait, the member far from the target); Meitou: the looter's crime and steal rolls still apply to a take (`TakeLootItem.Receiver`, `PutLootItem`).
  The data panel is the same for every character window, the loot window and a pinned one (**Verified**: the window update `FUN_14070f3c0` calls the owner object's slot 40 (+0x140, `Character::vftable`, `FUN_1405d4260`, mask 0xf) with the window's DatapanelGUI, created by the layout `FUN_14014eee0` as `Character_Inventory:<name>` / `FUN_14014f570` for animals; the title is the owner's name). Meitou fills it for `inventory`, pinned and `loot` alike; the burden word of a body comes from the grid's `Burden` (a body has no HUD view).
  **Which lines** (**Verified**, `FUN_1405d4260` disassembly, mask 0xf = 0x1405d42ef..0x1405d7455; status object S = Character slot 14 (`+0x70`), S+0 slave state): every character: `Total Weight:` and the burden row (blank label, value `-Weightless` ... `-Overloaded`, thresholds above). Then the character's faction (slot 11, `+0x58`): **not the player's** (faction `+0x250` null): only the trader lines when the character is a trader (`Money:`, `Merchant Info:`, `Prices:`, `Buys Stolen Goods`; Meitou: not built) and the panel ends, so a looted body or a stranger shows weight and burden only. **The player's faction**:
  - `Disguise:` value = the uniform faction's name (S+0x108 non-null) in Main, else `None`; tooltip `Not currently in disguise.` at S+0x100 (disguise level) <= 0, else the rows `Clothing disguise:`, `In secure location:`, `Same faction:`, `Slave owner recognition:`, `Someone knows me personally:`, `Disguise blown:` (seconds, S+0x110) and `Total:` (level x 100). A second row follows with a 4-space label: `-` at level <= 0, else the percent (`{n}%` of S+0x100 x 100, Main) or `Blown!` (Bad) when S+0x110 > 0. Meitou: `InventoryLayout.DisguiseLines` from `CharacterSnapshot.Disguise` ([disguise](perception.md#disguise)).
  - `Slave of:` S+0 <= 0: value `-`, label and value Greyed, tooltip `You are a free person.`. S+0 > 0 (1 slave, 2 escaped; 3 ex-slave): the owner faction's name (S+0xe0, name at +0x1a8) in Bad, tooltip `The faction that owns you.`; **without an owner the line is not added**.
  - `Looks like slave:` S+0 <= 0: `-` Greyed, tooltip `You are no slave.`. Else `{n}%` with n = int(S+0xf4 x 100), Bad when S+0xf4 > 0.1 (else the default colour); tooltip `How much you look like an escaped slave...` followed, for slave states, by the rows `Clothing:` (S+0xf0), `Minimum (Escaping):` / `Minimum (Ex-Slave):` (S+0xec set: 10 / 1 %, floors) and `Total:` (Meitou: the first text only).
  - The level S+0xf4 (**Observed**, `FUN_1405a51e0`, run for a character of the player's faction; constants read from the binary): reset to 0; inventory sections by item-slot id 3, 5, 6, 9 (**Observed**: 3 hat, 5 body armour, 6 legs, 9 boots): section 3 empty + a character flag (`CharacterHuman` slot 124, anim-class field `+0xe8` -> `+0x168`) +0.4; section 5 empty +0.1, or a locked piece (item slot 94 non-null, shackles) +1; section 6 empty +0.1, a locked piece +1, a piece with `+0x244` = 6 (slave clothing, **Observed**) +0.5; section 9 holding a locked piece +1, no piece in an existing section +0.1. S+0xf0 = that sum; state 2 doubles it; state 3 (ex-slave) below 0.01 becomes 0.01 (S+0xec = 1), state 2 below 0.1 becomes 0.1 (S+0xec = 10); above 1 becomes 1. Meitou: `CaptiveSystem.LooksLikeSlaveLevel` (a locked piece counts 1 only in the armour, legs and boots sections, none elsewhere, **Verified** `FUN_1405a51e0`; the flag taken as true; an ex-slave (3) keeps at least 0.01; S+0xec not modelled).
  The character parchment has separate label/value rows: Total Weight, a burden description, Disguise, Slave of, Looks like slave. Meitou uses 8 by 10 for new pockets and retains taller loaded inventories when saved items require it.
  Total Weight `W/M` (**Observed** in the exe, checked on three characters of the owner's save against the original): both truncated; M = strength × the stats multiplier
  (1 for people, an animal's age: **Observed**, the player's own dog at age 0.011655 and Garru at 0.1795951, both strength 100, show 16 and 32) × its injury multiplier +
  `encumbrance base`, without `carry weight mult` (that only enters the encumbrance factor, [character-stats](character-stats.md)). A melee weapon weighs by its level, manufacturer and
  material (`WeaponStats`: the larger of `weight kg` × the maker's weight mod and 40 × blunt × `weight mult` × `weapon inventory weight mult`; a Falling Sun 30 kg), armour by its
  coverage ([Item tooltip](#6-inventory-trade-dialogue-build)). W leaves out a living holder's death items ([animals](animals.md#death-items)) and includes `carry person weight` while carrying someone (Character `+0x348`, **Verified** `FUN_1405d4260`: the same sum as the carried-weight function `FUN_1405c89d0`, [carry-loot](carry-loot.md)); one character
  reads 124 where the original reads 126, cause not found.
- **Trader window** (code `TradeWindows`):
  - Layout: `Kenshi_InventoryTraderWindow` (**Verified**: `FUN_140155ee0`, class `TraderInventoryLayout`, names the file; created by `FUN_1406e6af0` for a trading character or building).
  - Size (**Verified**, `FUN_140150570`): the grid is the trader's `backpack_content` section at the `Kenshi_InventorySlotSkin` size (25 x 25 px, read once from the skin). The grid is
    first sized columns x columns; the root window and `scrollview_backpack_content` grow by that size less the layout's grid size; then the grid takes its real rows, becomes the scroll
    view's canvas and is reparented into its client at 0,0. So the visible stock is square (as tall as wide) and the window scales with the column count. ARRANGE gets the caption "Arrange"
    and the inventory's arrange handler; `datapanel` holds the money. `Root` is `position_real`, a screen fraction (**Verified**, the layout file),
    while the cells scale with the interface: a stock narrower than the layout's grid (likely at a small interface scale) makes the growth negative. Meitou keeps the money box at
    its layout size and clips `datapanel` to that box; in Meitou UI mode the window matches the character inventory's height, places ARRANGE in the top right beside the money box and extends the scroll view to the bottom margin.
  - The scroll view is the `Kenshi_ScrollView` template (**Verified**, `kenshi_templates.xml`): a `Kenshi_GenericTextBoxSkin` frame, client 10 px in from left and top, `Kenshi_ScrollBarV`
    20 px wide 5 px off the right (arrows 12 px, track between, thumb `Kenshi_SmallBarSkin` at least `MinTrackSize` 10); the horizontal bar is off (`VisibleHScroll` false).
    Meitou draws it with the host's generic ScrollView ([widget runtime](../formats/mygui.md#widget-runtime-2026-10-20)): the stock grid is the canvas, the bar shows only when the stock overflows.
  - Placement (**Observed**, `FUN_1406e4960` decompile and the 2026-10-17 screenshot): margin = 5 % of the smaller screen side; inventory windows open at y = margin, the first at x = margin
    (a bag window first when attached), each next one where the previous ends: the character window at the top left, the trader directly right of it, same top.
  - Stock grid size (**Observed**, `FUN_140953850`, the shop wrapper's constructor): the trader's `backpack_content` is one merged section, `columns` wide and `ceil(cells / columns)` high.
    Columns start at 18. A shop run by a building takes the widest storage section among the building's containers (at least 18) and the sum of their cells; a squad trader, or a building
    shop without cells, is 18 x 18 (the squad's backpack sections are collected but add no cells). The base game's buildings all store 18 x 18 (`storage size width/height`, the editor default;
    367 records with a size, none wider; `gamedata.base`), its backpacks 8 x 8 to 20 x 20. Meitou's squad stock is 18 x 18, the width the 2026-10-18 screenshot shows (18 columns, scrolled rows); a building shop's window is
    this merged section, filled with copies of its containers' items ([economy](economy.md#building-shops-observed-decompile)).
  - Right click (**Observed**, `FUN_140716a40` wires the section widgets, `FUN_1407169a0` the release, `FUN_140714a20` the right-button handler, `FUN_140713d20` the move): with a second inventory
    window open it moves the item to the other window.
    - *Use first* (`FUN_14070d070`): only an item whose class returns itself from item slot 94 (offset 0x2f0) has a use. The default returns nothing (**Verified**: the Item, Weapon, Armour, Gear
      and MapItem vtables all share it, so food, medkits and ordinary gear never reach it); `LockedArmour` (shackles) does, and its right click opens the context menu on it (`FUN_1407a6bc0`, verbs such as
      Unlock Shackles, Use Tools, Use Strength: [locks](locks.md)). A right click on food does not eat it. Meitou offers the shackle verbs on the character's context menu instead.
    - *Fence prompt* (`FUN_140715290`): a stolen item (it has an owner of kind 1 or 0x22 other than the seller's faction) that a trader who is not a knowing fence would buy is held back
      while a modal asks "You have a {1}% chance of getting caught selling this stolen item.\nFence it anyway?" (title "Fencing Item"), {1} = 100 - floor(100 x chance + 0.5) with the chance of
      `FUN_140793490`; it is asked only when that chance is below 1. While it is open further clicks are swallowed; Yes repeats the click (or the drop), anything else drops it. The drag-and-drop sale
      asks the same.
    - *The move*: one unit (a stack of 2 or more is split, the new stack's quantity 1) goes to the first section of the target inventory that accepts the item's slot type and has room, which for
      worn gear is its equipment slot, and only if none takes it any general grid section (type 7); then `RClickAutoTrade` (`Sell_Item` for a sale) is posted. Shift (**Verified**: scancodes 0x2a / 0x36 set `DAT_142133449`) repeats the move until one fails, so the whole stack. Failures use the codes of the
      messages below (no room, can't afford), whatever window the item comes out of or goes into, a building's too (**Observed**, `FUN_140714a20` posts the result of the move). Meitou: "{name} has no room
      for {item}." for a take into a character or a put into a loot, "No room for that item." for a put into a building or container. Into another owner's character (`FUN_14070dcd0`): its open bag window first, then its character window when the bag has no room; sections of the
      item's slot type first (the owner tag, **Observed** in the disassembly of the lift `FUN_140713d20` and the drop `FUN_140715560`; each inventory window is registered (`FUN_14070f2a0`) with a flag "owned by the player's faction" (`Faction+0x250`). An unowned item crossing a non-player window takes that window's owner as its proper owner (slot 0x348); an owned item crossing into the window of its owner, or of a member of the owner's faction, has the owner cleared (`setProperOwner` slot 0x2b0 with an empty handle). In a trade, an equipped item of a non-player owner does not lift: "That's not for sale." (code 0xc)), then general sections other than `out`.
    - *Money is never split* (**Verified**, `FUN_140713d20`: the one-unit split `FUN_14057c030` is skipped for item function 14 at `+0x124`, as for a stack of 1): a right click on cats moves the whole stack to the other window with or without Shift, and into the player's window it becomes cats (`FUN_14075f700`, the item is removed; the move tests only that the target window is registered as the player's faction's, whatever window it came from, so cats right-clicked out of a container or a storage become cats too). A drag differs (**Verified**, `FUN_1407139a0` has no money case): one unit is lifted unless Shift / Ctrl. Meitou: `InventoryCommands.ClickCount` makes a right click's count 0 for money (loot, container, storage); `PlayerSystem.CashTaken` turns money a player's character takes into cats (out of a loot, a container or a machine's storage, into its own window or a squadmate's).
    - *Own windows only* (owner of the player's faction): a blueprint (RESEARCH-type item) is learned and used up ("Research already known" / "Failed to learn from blueprint: Technology
      requirements not met"); a MAP_ITEM reveals its places ("{1,num} location(s) added to the map." and used up, else "You already know all these locations, no new information can be
      learned."); money (item function 14) gives "{1,num} cats added." and is removed (money moved across a player / non-player window boundary converts the same way). Otherwise inside its own
      inventory: a grid item goes to its matching slot (equipped), a worn one to the grid; failing that the own limbs window, then the own bag window. An item in the open bag goes to its matching slot, else to the main grid (**Observed**, `FUN_140714a20` calls the move `FUN_140713d20` with the character itself as target before trying the bag; Meitou `QuickMove`, issue 315). The worn bag never goes into its own open window: with no room for it in the grid it stays on, with no message, and with room it goes to the grid; a spare bag in the grid gives "Can't wear that item." and goes into the open worn bag (**Observed**, 1.0.68 plain game, the worn bag holding goods, the spare empty; issue 703).
    - Meitou: `PlayerInterface.InventoryRightClick` buys or sells one unit (Shift all); a bought weapon goes into a free `back` then `hip` cell and armour into its empty slot
      (`InventoryCommands.TryEquip`), the rest of the stack and everything else into the first free cell; a stolen item a non-fence shop may catch asks the prompt above (`TradeItemView.FenceOdds`).
      Window to window (loot, container, storage) the units go by `InventoryCommands.MoveInto` (the open bag window first, then slots, then the main grid). Own windows only: `ReadMapItem`, else
      `QuickMoveItem` (money, equip / take off, prosthetic onto its stump, main grid to the open bag and back, a blueprint read: [blueprints](buildings-production.md#blueprints)). Owner tag: `HeldItemTheft.MarkFor` clears `StolenFrom` when the item goes to a member of that faction; marking it is the theft rules above.
  - Reference screenshot (**Observed**, 2026-10-17, from a video): `Money:` label left and `c.442,269` right in the money box, stock icons at their footprints with plain counts bottom
    right, a vertical scrollbar, no other panels; the HUD stays. The character panel reads `Disguise: None`. Its text boxes and empty cells are dark, where the install's skins draw parchment.
- **Character trading window** (`CharacterTradingWindow` `FUN_14072a880`, rows `FUN_14072a070`; DA 41 / 42 / 43 / 48, [economy 12](economy.md#12-slaves-prisoners-animals); code
  `TradeWindows`):
  - Layouts (**Verified**, install's `data/gui/layout`): `Kenshi_CharacterSelectionWindow`: full-screen `Root` (PanelEmpty, no mouse) holding `TradePanel` (Kenshi_FloatingPanelSkin,
    caption "Character Selection", never drawn: a plain MyGUI `Widget` has no text (**Observed**), 0.302 0.120 0.414 x 0.567 of the screen) with `CaptionTextBox` (title), the `CharacterSelectionItemBox` ScrollView (Kenshi_ScrollViewEmpty),
    `ConfirmButton` ("CONFIRM") and `CancelButton` ("CANCEL") at the bottom right, `lbTotalMoney` "Total:" + `MoneyAmountTextBox`, `SelectedTotalTextBox` ("0 / 0", bottom left),
    `lbBuyersMoney` "Buyer's money:" + `TotalMoneyBuyer`. `Kenshi_CharacterSelectionBox` (a row, Kenshi_FrameSkin, 0.3776 x 0.1806 of the screen): `Portrait` (ImageBox) with
    `NameTextBox` nested at its bottom, `PriceTextBox` above it, `StatsTextBox` holding `DataPanel1` and `DataPanel2` side by side, `CheckBox` (Kenshi_TickBoxSkin) at the right.
  - Runtime (**Observed**, decompile): the title and the confirm caption come from the handler ("Selling Slaves" / "Sell", "Buying Slaves" / "Buy"), cancel reads "Cancel"; the total
    is `c.{total}`, the count `{selected}/{rows}`, the buyer's money `c.{money}`. Refresh (`FUN_1407281c0`): confirm is enabled only with a row ticked and the total within the
    buyer's money; an unaffordable total gets a colour prefix (Meitou: Bad). No confirmation box: confirm runs the handler and closes the window, cancel closes it.
  - Meitou: the rows stack down the scroll view at the row layout's height and the view's width (engine choice); the panels are label/value
    lines; the portraits are drawn into atlas cells after the squad bar's (and the conversation's two while no conversation is open); rows past the last cell show none.
- **Item tooltip** ([Tooltips](#tooltips); **Observed**, decompile): name, then `Value` (`c.{1,num}` with ` (+N%)`/` (-N%)` when the price factor is not 1) and `Sell value` (`FUN_14079e7a0`; one unit's price, slot 81 with `sell` 0 and 1, **Verified** in the decompile, not the stack's); weight `{1,num} kg`,
  quality, charges, damage, nutrition and kind lines (`FUN_1407ae130`); armour classes and resistances (`FUN_1407a1650`), opened under the name by `Faction Uniform:` and the uniform's faction (`Armour+0x1e8`) for a faction's uniform piece (**Verified**, decompile: label Bad, faction name Bad, Ink when the faction is the player's ally by `FUN_1406b2630`, the same faction or relation 50 and up), before `Buyback` and `Stolen`; `Stolen` / `Stolen from:` (`FUN_1407a0ea0`; shown while the item counts as stolen for its holder, `FUN_14079e550`: a storage's or container's items for the building's faction, **Observed** in the decompile); `Buyback` (`FUN_1407a13a0`).
  Meitou: the rows listed under Tooltips ("Meitou item rows"), and:
  - **Armour** (`ArmourTooltip`; rules **Observed** in the exe, `FUN_1407a1650` and `FUN_1407a33a0`, numbers checked against the owner's screenshots of the original
    (2026-10-24: Samurai Armour at grades 5, 20, 40, 60, 80, 95; modded Samurai Legplates at levels 80 and 95) and the wiki's six-grade Legplates table):
    - Stats come from the item's `level` (the grade's quality, 95 for Masterwork), not `quality`, which is 100 on the player's saved armour; t = level × 0.01 in single
      precision, level 0 counting as 1. The original's saves also hold armour at level 0 and quality 100 (**Observed**: about 50 pieces in each of the owner's saves).
    - A piece whose record lists no `part coverage` (sandals, goggles) prints neither the grade nor the class, material and resistance lines; the grade line
      also needs 0 < level < 100 (**Verified**, `FUN_1407a1650`: the grade waits on the size of the piece's coverage map `+0x2c8`, the rest jumps to the weight
      when `part coverage` is empty; issue #2031).
    - `[<Grade> Grade]` in its `ItemGrade` colour (a crossbow only that, from its `level`); `[Heavy Armour Class]` / `[Metal Plate]`; Blunt and Cut resistance, then
      Cut resistance efficiency (1 - cut into stun) only below 100 %, as whole percent truncated (61.75 % reads 61 %); Harpoon resistance `85 pts`, truncated (level 80:
      71, not 72).
    - Weight: the part coverage summed (the Chest × 1.5, truncated; 100 when 0) × 0.05 × the material factor (cloth 0.1, leather 0.25, chain 0.9, plate 1), × 1.25 for a
      hat (slot 3), × 0.5 for slot 8, at least 1, when the level is above 0 and the record lists coverage (else `weight kg`); printed as whole kg, truncated. The Legplates
      (20 kg in the record) read 12 kg; the wiki's five Samurai weights come out.
    - Outside a trade, Value and Sell value at the item's level with no trader (Sell = Value × `loot price mult GEAR`, truncated; Masterwork Legplates c.16,262 and
      c.4,065). Meitou prints them for armour, weapons and crossbows; other items get the unit price with no trader (`Market.UnitPrice`).
    - `[Coverage]`: the original prints the highest percentage first, equal ones in the order Head, Chest, Stomach, Right Arm, Left Arm, Right Leg,
      Left Leg (**Observed** on the Samurai Armour and Legplates). Meitou (#2165) instead prints the health panel's order (Head, Chest, Stomach, Left Arm,
      Right Arm, Left Leg, Right Leg, [Part order](character-stats.md#part-order)) and no percentage sort, so it departs from the original here.
    - `[Skills]` (**Verified**, `FUN_1407a33a0` and `FUN_140898e90` decompile), the rows that are not neutral, in order, red below neutral and green above:
      Stealth effect (`ArmourPiece.StealthOf`), Crossbows effect (`ranged skill mult`), Dodge skill effect (`dodge mult`), Athletics effect (`athletics mult`
      × the class column: medium lerp(t, 0.85, 1), heavy lerp(t, 0.8, 0.95); 1 for slots 3, 5 and 8; hidden between 0.97 and 1), Combat speed effect
      (`combat speed mult` × heavy lerp(t, 0.9, 1); 1 for a hat), Dexterity effect (`dexterity mult`), Attack damage effect (`damage output mult`),
      Assassination skill (`asassination mult`), Fist protection (`(1 - fist injury mult) × 100%` in Good when below 1), Melee attack/defence bonus (when
      `combat attk bonus` and `combat def bonus` match and are non-zero; else separate Melee attack bonus and Melee defence bonus; both zeroed for slot 6 legs),
      Martial arts bonus (`unarmed bonus`), Perception bonus (`perception bonus`); integer bonuses carry a leading `+` when positive (`FUN_14079f650`).
    - Then a blank row and the record's `description`; for an item with a `crafter` (save key, written only when set) a blank row, `[Crafted by X]` and "High quality
      armour crafted by the renowned smith X of <player faction>." from level 70, else "Crafted by the smith X of <player faction>.". Meitou, in a
      multiplayer game: crafting stamps the smith's clan and its players on the gear (`CraftSignature`; save keys `meitou crafter clan`/`players`),
      a line `Player: {1}` / `Players: {1}` follows the heading (weapons too) and the sentence names that clan, not the viewer's. The light, medium and cloth
      tables were read from the exe but not compared in game. Meitou: combat
      (`CharacterAssembly.MakeFighter`) and trade prices (`Market`) still read armour's `quality`, not its `level`. Weapons, food and tools have no stat lines yet.
  - **Crossbow** (`FUN_1407b0750`, the Crossbow item's first tooltip function; **Verified** rows, labels and number formats in the decompile; units read from the exe's constants: `s`, `m`, `m/s`, `x`):
    grade (shared code), `Buyback`, `Stolen`, then `Crossbow class` (Main) and rows with a hyphen label (Ink) and a Main value: `Damage:` `min-max` (ints, the gun's pierce ends after the
    quality lerp, `bow damage 1/99` and the global damage multiplier), `Accuracy deviation:` `{p=2} degrees`, `Reload time:` `min-maxs` (2 decimals), `Range:` range × 0.1 as `Nm`
    (0 decimals; Meitou: `Nyd`, range × 0.1 / 0.9144, while the Speed units setting is mph), `Velocity:` shot speed × 0.23 as `Nm/s` (Meitou: `Nft/s`, the m/s / 0.3048, with mph), `Blood loss:` `{p=2}x` (the item's bleed multiplier), `Required skill:` the `accuracy perfect skill` int; a 15-dash rule (Grey);
    `Ammunition type:` the ammo item's name, `???` with none; `Damage vs robots / humans / animals` and `Damage vs <race>` (signed percent rows as the weapon's, `FUN_14079f650`);
    a 16-dash rule; `Weight` whole kg truncated; then the shared prices (`FUN_14079e7a0`). Meitou builds all of it from the gun at the item's level × 0.01
    (**Observed**: the original reads the item's own gun; its quality input is not traced, Meitou's simulation uses the level too); `race damage` rows have no crossbow field in Meitou.
- **Fencing prompt** (**Observed**, `FUN_140712920`, which writes it to a global string), shown for a stolen item over the trader, and in the hovered item's tooltip while trading as
  `FENCING CHANCE:` `N%` (Bad) after the kind markers, before `Stolen from:` (**Observed**, a vanilla screenshot, #330; Meitou for the goods the shop rolls on): stolen from the trader's own faction, `Fencing chance:` and `N%` (`FUN_140793490`) in Bad;
  else (another faction, or an owner that does not resolve), when the trader's squad does not fence it (it buys stolen goods and the owner is not of that squad, [economy](economy.md#fencing-stealing-and-smuggling)),
  `Stolen goods?` / `No problem!` in Good; otherwise `Fencing chance:` too (the branch falls through, **Verified** in the decompile). Meitou (`TradeSystem.Publish`, `TradeItemView.FenceChance`): `Fencing chance:` for every stolen
  good the shop rolls on (`TradeSystem.Fences`), whoever it was stolen from, with the roll's own odds shown capped at 100% (the original prints `int(odds x 100)`, so 110% for a good nobody looks for); `Stolen goods?` when the shop does not roll. Differences left
  (**Observed**): the original prints a chance for an owner of the trader's faction even when its squad does not roll, and prints nothing for an owner whose faction has `+0x250` set; Meitou follows the roll. Stealing from a stock shows `Stealing chance:`; illegal goods
  checked first, against the culture of the trader's faction: `ILLEGAL GOODS!` / `NO!` (`DAT_141707808`) in Bad, or for a trader with `+0xed` (buys illegal) `Illegal goods?` / `No problem!` in Good (**Verified**, decompiled; whose faction is read is **Observed**). Meitou shows the same answer on hover and drag, using the town faction as the sale does.
- **Stealing chance** (**Observed**, `FUN_140712920` per open inventory window, `FUN_1407138b0`): for the item under the mouse in a window (not its `outside`
  section) whose partner window (the opener's, `FUN_14070dcd0`) would steal it (`FUN_140711740`: not a CAMPING building, not the player's own; its
  character branch, vtable `+0x248` and `FUN_1405cb320`), `Stealing chance:` and `{1,num}%` of the steal chance `FUN_1407944d0`(opener,
  owner, item) x 100 in the Bad colour; a trader's window takes the fencing branch instead. The item is passed, so an equipped item shows the x0.75 the
  drag's roll leaves out. Meitou (`CrimeSystem.StealChanceOf`, `InventoryItemView.StealChance`): a `STEALING CHANCE:` row in the item's tooltip, as the
  fencing row, capped at 100%, for the open loot (only while the owner watches: a down body shows none) and the open container (#702).
- **Burden row** under Total Weight (**Verified**, `FUN_1405d4260`): by the carry speed factor, >= 0.95 `-Weightless`, >= 0.75 `-Lightweight`, >= 0.5 `-Moderate` (Main), >= 0.1 `-Heavy`,
  else `-Overloaded` (both Bad). The same function gives a trading character's panel its name, `Money:`, `Merchant Info:`, `Prices:` +/-N % and `Buys Stolen Goods` lines.
- Colour tags in code (**Verified**, static initialisers `FUN_14158a...`): #afa68b, #140806, #492620, #59231a, #bf4834, #a8b774, #444444, #777777, #14ffdc. The strings `DAT_141f49248` + 0x28 k (k = 0..8; initialisers `FUN_14158a2a0` + 0x40 k, **Verified** 2026-10-23) are #afa68b, #140806, #492620, #59231a, #bf4834, #a8b774, #a8b774 again, #444444, #777777.
- **Disabled slots** (red `disabled` state; the section's byte `+0xd0`, set by `InventorySection::setEnabled` `FUN_140745ea0`, which marks the window for a refresh; the section GUI passes it to its MyGUI widget's `setEnabled`, `Widget` vtable slot 5, **Verified**: `FUN_14014e3d0` / `FUN_14070cc80` and the slot read from the `??_7Widget@MyGUI@@6BIObject@1@@` vftable `MyGUIEngine_x64.dll` exports; `Kenshi_InventorySlotSkin`'s `disabled` state is the dark red-brown tile at 826 553, `normal` the pale one at 826 583): `CharacterHuman::validateInventorySections` (`FUN_1406218f0`, **Verified** decompile; race bytes `+0x7e` / `+0x7f` / `+0x80` are `no hats` / `no shirts` / `no shoes`, loader `FUN_14042efa0`) enables every
  section, then disables and empties `shirt` for a race with `no shirts`, `head` with `no hats`, and `boots` with `no shoes` or while both legs' `getLimbState` is set (lost or
  replaced). **Verified** (decompile): "empties" destroys every item in the section (`FUN_140749c20` with its delete flag, "clearAllItems"); for boots with shoes allowed the first worn item is first
  taken off through character vtable slot 53 (`FUN_1405ca740`), which places it in the world just ahead of the character (the scalar of the offset is not readable) and removes it from the
  inventory: worn boots are dropped, not packed. With `no shoes` nothing is taken off, the items are destroyed. Callers (vtable slot 130 `+0x410`, **Observed**: a scan of the `+0x410` virtual calls, whose other hits are other classes' slots): the human inventory build
  (`FUN_14062c4e0`, slot `0x2c0`, before the clothing is added) and the severing of a leg (`FUN_14064edc0`, parts 2 and 3); **Verified** (decompile): also the character editor's close
  (`FUN_1405f5d10`) for each human of its list when not in mode 1 (the window's byte `+0x1c0` is mode == 1, set in `FUN_1405f4dd0`), right after `starting health`, so a race
  switched at a new game loses what it wore in the sections it closes. The other `InventorySection::setEnabled` callers are the furnace, crafting benches and animals. Meitou:
  `InventoryCommands.SectionClosed`, `CharacterSnapshot.ClosedSlots`, drawn disabled and refusing drops and every automatic equip (`TryEquip`, `Transfer`, `MoveInto`: trade, pick-up, loot, scavenge, storage, slave clothing);
  `InventoryCommands.ValidateSections` runs when a leg is severed (the limb queue of `PopulationSystem`) and for the start's squads when the creation ends (`CharacterEditing.EndCreation`):
  boots dropped 3 ahead of the character (as a dropped held item, engine offset), the rest destroyed.
- **Unknown**: the trader window's panel lines beyond Money.
- Item placement failure messages (FUN_14070f7e0; the checks behind them are in [economy.md](economy.md#shops-and-transactions)): Out of trading range; No room for that item; You can't
  afford that; The shopkeeper can't afford that; That's not for sale; Got caught stealing; Smugglers only buy
  illegal goods. Stealing and fencing chance text: FUN_140712920. Item icon: FUN_140711200.
- Item icons (inventory and trader cells; code `ItemIcons`, `ItemIconStyle`, `ItemIconCache`, `ItemCells.AddItemCell`, `CharacterRenderer.Icons.cs`; the game's code is FUN_140711200
  building the cell and FUN_140847bf0 choosing the picture):
  - **Which kind** (**Verified**: FUN_140847bf0 decompiled, and against the saved pictures below). The game draws an item's icon from its mesh when the record is a WEAPON or its
    `auto icon image` is true (fcs.def default: true for CROSSBOW, ITEM, NEST_ITEM, WEAPON; false for ARMOUR, CONTAINER, LIMB_REPLACEMENT, MAP_ITEM; the base game's records all store it).
    Any other record shows the PNG its `icon` field names, else `default_icon.png` (`data/items/icons`; the game logs "[Icon] Missing image"). The name is looked up by its bare name in
    the `Icons` resource group alone (`resourceExists("Icons", name)`, FUN_140847bf0, **Verified**): `Water.png` is also `data/materials/water.png` in General, a water normal map.
  - **Static files** (**Verified**, base game): 318 records (ITEM 268, ARMOUR 31, MAP_ITEM 17, CROSSBOW 2) name a PNG under `data/items/` (`.\data\items\icons\Fuel.png`, a few in
    `armour\pants\`); all 318 exist (**Observed**). The files are sized to the footprint at 25 px a cell (75x75 for 3x3, 150x25 for 6x1; **Observed**).
  - **The game's saved pictures**: it looks for the texture name in its `Icons` resource group first and draws only when it is not there, saving `<install>/data/icons/<name>`.
    The name is the item's string id, `.`, the instance's material string id and, only when the item has a colour record, its `dont colorise` is false and the material has a non-empty `color map`,
    `.` and the colour's string id (FUN_140845e80 and FUN_140847bf0, **Verified**). The folder is made on the player's machine, so it holds only items they have seen (**Observed**: 842 files,
    all of that form; 116 with a colour; also mod items; `data/icons/buildings/` holds BUILDING pictures, see "Building icons"). Every picture of a base-game record is of a drawn kind
    (test `Every_picture_the_game_saved_of_a_base_game_item_is_of_a_kind_it_draws`) except limbs.mod's eight severed limbs (ITEM with a static icon). The group also holds each enabled mod's `icons`
    folder (resources.cfg lists `./data/icons` in `[Icons]`; mod folders join the group of the matching data folder), so a picture a mod ships as `icons/<item>.<material>.png` is that item's
    icon and the game never draws it (a worn unarmed weapon also takes its own material's picture, [characters](../characters.md#worn-unarmed-weapons)). The colour is
    mostly not the record's own `color` reference (15 of 116 are), so it is the instance's colour ([clothing colours](../characters.md#clothing-colours)).
    A WEAPON's material is a manufacturer's model: the 19 saved Katana (476) pictures are named by exactly the `weapon models` (MATERIAL_SPECS_WEAPON) of the WEAPON_MANUFACTURERs
    whose `weapon types` list it (**Observed**, `meitou-tools icons` against the saved pictures). `meitou-tools icons <folder>` draws every item's icon by these names (a weapon once a model).
    **Observed** (Steam 1.0.65, stock data, Trader's Edge): opening a Large Backpack draws both uncached Catun No.2 blades, Horse Chopper
    and Holed Sabre. The tooltips identify the model and `kenshi.log` shows both 512×128 pictures ending in `.1061-gamedata.base.png`.
  - **How it is drawn** (**Verified** against FUN_1408473d0, FUN_140846060, FUN_140845f30 and FUN_140840380): a picture of 50 x 50 pixels a footprint cell, each side rounded up to a power of two (saved
    files: 5x4 256x256, 7x1 512x64, 8x2 512x128, 2x6 128x512, 3x3 256x256); a perspective camera, vertical field of view 45 degrees, aspect the footprint's, at (0, 0, 5 x `icon zoom`) looking at the origin;
    the item's node at (`icon offset H`, `icon offset V`, 0) turned by pitch (`icon offset pitch`), then yaw (`icon offset yaw` - 90), then roll (`icon offset roll`) about its own axes. A WEAPON uses the
    fixed pitch -90, yaw -90, roll 90, its `bare sword` mesh (the others `mesh`) and a node scale of (`scale thickness`, `scale length`, `scale width`) times `overall scale`, the item's times the material's.
    fcs.def defaults: zoom 2.7, V -8, yaw 90, the rest 0; WEAPON and CROSSBOW zoom 1.0 and V 0; WEAPON H -4. The material is a clone of `RTTIcons_Coloured` (mesh with vertex colours), `RTTIcons_DXT5N`
    (one item kind, 0x11) or `RTTIcons_Base`, double sided for `material type` 2, textured from the instance's material record. Lighting (rtticons.hlsl, lightingFunctions.hlsl): one white punctual
    light along the view axis, no ambient: colour = albedo x pi x N.L x 0.6 + GGX specular (roughness 1 - 0.99 x gloss, F0 0.4), stored linearly in an 8-bit target; the background is transparent.
    Gloss is the material's `specular mult` (default 1) x the diffuse alpha. The REFLECTION term is on: the albedo is lerped towards the cube's colour by gloss^2. The cube is the
    `reflectionMap` texture alias (default `cloudy_noon.jpg`, missing from the install). Not black: a black cube leaves every glossy
    saved picture 3-15 % dark (Tin Can, Drifter's armour 2156, 96014-rebirth.mod), while a constant grey of 0.5 fits them within 3 % and the gloss-0 materials (686, 2191) are
    unaffected (**Observed**, mean colour in `Icons_drawn_from_the_mesh_cover_the_same_part_of_the_picture_as_the_games_saved_ones`, greys 0.4-0.7 tried). The specular view vector is -normalize of the world position, with the normal and light negated too (rtticons.hlsl): it points from the item's origin, not to the camera. A submesh 0 with
    vertex colours takes `RTTIcons_Coloured`, which multiplies the albedo by them. A missing texture map is white; the dye's alpha is the COLOR_DATA top byte (0 in every record:
    no `paint factor`); the binormal is cross(T, N) x tangent w, stored binormals ignored; the cut-out is the material's `alpha threshold` / 255 (default 128); mip bias -0.5
    (rtticons.hlsl, rtticons.material, FUN_140846060, FUN_140841a50, **Verified** in the source and decompile; fitted against 22 saved pictures with a CPU model, mean error 3.4/255).
  - **Meitou's order** (`ItemIcons.Choose`): a drawn kind takes the game's saved picture of exactly that item, material and colour (`ItemIcons.ColourOf`, below), then a mod's picture of that name (`ItemIconFiles.ModIconFolders`; also with the
    `icons` switch on Meitou, a mod's picture being drawn by its author), then Meitou's own saved one
    (`%LOCALAPPDATA%\Meitou\icons`, same names, emptied when its `version` file is not `ItemIconFiles.IconVersion`; an item without a material of its own is named by its first), else is drawn by `CharacterRenderer`
    (below); the other kinds take their static file, else `default_icon.png`; with nothing (or while the picture loads), the cell shows the item's name.
  - **Meitou's drawing** (`CharacterRenderer.Icons.cs`, `ItemIconStyle`): the character shader's item mode (negative `FogDistance`) draws
    the full mesh into a UNORM texture shown with `ImageFlipV`. Workers read the meshes (`CharacterContent.IconMeshReady`). Up to 8 upload per frame.
    **Observed** (#3532, Windows Vulkan): GPU feedback for a distant wearer can keep shared textures coarse. UI lookups request full quality
    independently of the world view. Each frame checks up to 16 icons in queue order and draws up to 16 (4 supersampled). After 300 updates
    an icon can draw once with available mips. A cut-out still needs a resident normal mip or a confirmed missing file. Under memory pressure
    a displayed fallback can use full mips loaded by another user without keeping its source textures resident. Once pressure ends, the next
    lookup requests full quality again. Only the final picture in the chosen mode is read back and saved (`CharacterRenderer.IconSaveDirectory`).
    The game writes its pictures into the install; Meitou leaves the install alone.
    The `icons` switch (Item icons): Faithful as above; Meitou (default) draws each icon 4 x 4 supersampled into a half-float picture and averages it by coverage into the icon
    (`CharacterRenderer.EnhancedIcons`, the portraits' `PreviewResolve` with no tone curve or grade), shows none of the game's saved pictures and saves its own in `icons\supersampled`.
    Meitou applies the gloss multiplier (`PartMaterial.GlossMult`, the shader material's `shirtColour.w`), the reflection as a 0.5 grey cube, the origin view vector, the vertex colours, white for a
    missing map, the zero dye alpha and the binormal (`Model.Build` `tangentSign` for icon meshes, kept apart from the characters' as `CharacterContent.IconBones`). Mean colour against saved pictures of vanilla meshes: identical on Small Backpack, Cap and Ninja Pants, within 2/255 on Heart Protector,
    Rag Loincloth and 2167, within 3 % on Tin Can, 2156 and 96014. Samurai Boots (549) is 28/255 brighter than its picture (its
    record's mesh path is missing). Not done: generated tangents, the mip bias; Plated Drifter's Leather
    Pants (`specular mult` 4) fitted its picture better without the black reflection, not yet checked against the grey cube. Many saved weapon pictures in a modded install come from mods' meshes (Iron Stick:
    Warrior Moon's `Iron Stick Bare.mesh`), so they are not a reference for the vanilla mesh. An icon is dyed as worn clothing is, by the instance's colour (`ItemInstance.ColourId`; with no instance, the record's own `color`) when the item's `dont colorise`
    is false and the material has a `color map` (`ItemIcons.ColourOf`). **Observed**: the game saved Thieves Backpack (rebirth.mod, `color` "black lighter")
    undyed, dyed with that colour (dark grey) and dyed 1297; an armour whose record names a `color` was saved with no colour part.
    **Verified** by `Cached_starter_icons_use_the_original_files_without_rendering_replacements` against the configured install: the sandbox preview's Rag Loincloth
    (`2308-clothes_v1.mod`, material `2312-clothes_v1.mod`) and Iron Club (`52295-rebirth.mod`, material `914-gamedata.base`) select their original cached PNG files directly.
    Their appearance is not evidence of the fallback renderer's accuracy; comparisons require the same item and material.
    **Observed** in installed `rtticons.material` / `rtticons.hlsl`: Base and Coloured variants discard fragments whose normal-map alpha is below 0.5;
    the DXT5N variant decodes X from alpha and Y from green without that transparency test. Meitou's fallback enables the Base normal-alpha cut-out at 0.5,
    separately from worn clothing's 0.6 threshold. `Icons_drawn_from_the_mesh_cover_the_same_part_of_the_picture_as_the_games_saved_ones` includes the starter icons and
    requires 99% silhouette agreement for the Rag Loincloth, whose transparent tears are missed by the opaque samples.
    Not done: the DXT5N variant (the item shader is used), bounding the icon textures
    (one per item and material seen, at most 512 x 512, colour only).
- **Building icons**: the build window's `BuildingImage` shows the chosen BUILDING's picture (FUN_1404e2040 calls FUN_14084af40 with 128 x 128, yaw -90, pitch 30; **Verified**, disassembly).
  - **Saved pictures**: looked up as `<string id>.png` in the `Icons` group (`data/icons/buildings` is one of its folders), drawn and saved to `data\icons\buildings\` only when missing
    (**Verified**). The install's folder holds 618 such files, all 128 x 128, 34 of them under 1 KB (nearly empty; **Observed**).
  - **How it is drawn** (**Verified**, FUN_14084af40, FUN_140845f30, FUN_140845bf0): the parts laid out as for the placement preview (`Materials_BuildingPreviewMaterial`) under a node
    pitched 30 degrees, then yawed -90, about its own axes; the entities' merged world box decides one more yaw of -90 when its half width (X) is less than 1.2 times its half depth (Z).
    The camera (vertical field of view 45, aspect 1, near 0.1, far 2000) looks down -Z from the box's centre and moves back until every corner is inside the frustum: by
    `half depth + max(half width, half height) / tan 22.5` (or the near distance). It renders through the `RTT_Deferred` workspace.
  - **Meitou** (`BuildingIcons`, `BuildingIconStyle`, `WorldObjectRenderer.Icons.cs`): the saved picture, else the ghost's parts (interior ones left out) drawn into a texture through the objects' program, framed from the loaded meshes' bounds (many files lack a bounds chunk), no weather, lit from the camera.
    The pictures' two pipelines (the colour and the solid program) are made with the first frame, under the loading screen (#1857: about a second each when made at the first picture).
    Against twelve base-game pictures (headless render, not a test): silhouettes agree to 0.999 or better, mean brightness within 10 % on ten, 17 % darker on Outpost s-IV; Stairs (`1092`)
    (the only one of them that takes the second yaw, and its framing matches) draws near-white: its material's `Severe_C_10.dds` averages 226 grey while the saved picture is dark, so the game tints it somehow. Not done: writing pictures to disk.
- Build window: categories, groups, research gating and the stats panel are in [buildings-production](buildings-production.md#build-menu);
  placement checks and messages (`FUN_1404e27e0`) and the build-map controls in [placement](buildings-production.md#placement).
- **Build menu search** (Meitou's, not in the original; `BuildSearchBar`, `BuildMenuSearch`; Meitou interface only, the Faithful one keeps the
  original's window unfiltered): a row the width of `MainPanel` sits on its top edge, in `Kenshi_FloatingPanelSkin`: a text box (frame
  `Kenshi_GenericTextBoxFlatSkin`, ink `Kenshi_TextboxStandardText`, hint "Search buildings" in the lists' selected-line ink,
  `Kenshi_ListBoxItemSkin` `normal_checked`), a clear button (`Kenshi_CloseButtonSkin`, enabled while the box holds text) and ticks (`Kenshi_TickBoxSkin`, labels `Kenshi_TextboxPaintedText`) for
  Categories, Buildings and Subtypes, all on by default. Every word of the query must appear, ignoring case, in a shown name. A category is listed when
  its name matches or one of its groups is kept; a group is kept when its category's name matched, its own name matches or one of its members (a group of
  more than one) does. A kept group lists all its members with the matching ones first, so its default pick and the right arrow's first steps are matches.
  Changing the query keeps the chosen group while it is listed and goes back to its default pick. Esc in the box empties it, a second Esc leaves it. The
  query and ticks stay while the game runs. A mod's `ChooseBuild` or a picked-up ghost whose building the search hides empties the query.

### 7. Tutorials

34 top-level `Tutorial_*` classes (85 with nested ones; **Verified**: rtti.tsv class names). `__tutorials.data`
(**Verified**: file bytes in the install - 136 bytes, little-endian u32 words `0xBAAAAAAD, 34, 0, 30, 4..33` - and
the writer FUN_140974500, whose log string names the class `TutorialManager::save`; the loader FUN_140974a50 reads
the same layout, **Observed**). The file is written to `./__tutorials.data` in the working directory:

| Field | Type |
|---|---|
| magic | u32 0xBAAAAAAD (bytes AD AA AA BA) |
| total | u32 = number of tutorial items held by the manager (34, equal to the top-level class count) |
| countA, then countA ids | the **active** list (manager +0x48: triggered, not dismissed; written first), empty in the sample |
| countB, then countB ids | the **pending** list (manager +0x28, written second), 30 ids 4..33 in the sample; an id in neither list is finished (the sample: tutorials 0-3 seen) |

- **Load** (**Verified**, `FUN_140974a50`): wrong magic is "Corrupted file" (treated as no file); ids outside 0..33 are skipped; items with an id at or
  above the file's total go to pending. No file: everything pending, and the manager is *fresh*.

**Manager** (**Verified**, decompile; KenshiLib 1ce4a16 names): 34 items, the id their position (`TutorialManager.Names`). Each frame (nothing while the
`tutorials` option is off) the queued drops leave pending; every 2 real seconds each pending item's trigger is asked in order, and those that hold
become active (a panel line that flashes, sound `Thing_Complete`); a change saves the file. The triggers (`TutorialManager.Holds`): 0-1 no
character editor and not loading; 2 about 22 s of calm (no PC in combat mode, unconscious or in a bed or prison: the counter +2 per poll, above
20); 3 item 2 ended and a PC in an outpost or town; 4 a PC needs first aid, 5 the same once 4 ended; 6 a PC in combat; 7 more PCs than at its first
poll (the newest kept as the recruit); 8 stolen goods on a PC; 9 a PC knocked out, 10 one out and one awake; 11 a PC imprisoned by any faction
but the Cannibals (`518-gamedata.base`), 12 by the Cannibals; 13 sneaking; 14 the steal pointer; 15 the selected NPC has a bounty; 16 PC hunger
below 2; 17 a PC playing dead; 18 a player production building; 19 a PC slave; 20 a faction uniform on a PC; 21 a full machine; 22 the selected
building is for sale; 23 a complete production building; 24 and 30 build mode is placing; 25 a complete crafting building; 26 the management
screen on tab 3 unless a crafting building is complete (then it drops itself); 27 the same with tab 2 and a research bench; 28 a complete research
bench; 29 a blueprint on a PC (quirk: any backpack wearer passes); 31 a player building at construction 0; 32 the prospecting window; 33 the
selected character has a stump. In Meitou multiplayer a PC is one of the viewer's own faction's characters, and the facts the world
finds (town, items, prison) are counted per human faction. Reset Tutorials: nothing active, all pending, the file deleted; pages are kept. ACTIVATE (Tutorials window) puts
an item back from page 0 (the recruit and prison items only clear their memory). Meitou lists code mods' tutorials after the 34, read-only
(no ACTIVATE; [modding](../modding.md#tutorials)).

**Pages** (**Verified**: the item and page constructors; texts matched to `main.pot`): each page is a `kenshi/TutorialsData.cpp` source line, a
skippable byte (Next reads SKIP when 0, CONTINUE when 1, FINISH on the last page) and its class; the table is `TutorialCatalog.Items`. Most pages
wait for the button; 17 move on by themselves while the window shows them (`TutorialAdvance`): camera moved and zoomed then 5 s; a player
character selected (the first page drops the selection); the selected character moves; the camera follows a character; the map tab seen then
5 s; Alt (town signs) then 5 s; first aid given then 5 s; the recruit selected; the stats window; the squad tab (4); a knocked-out PC selected; a
PC picking a cage lock then 5 s; a prisoner of that cage free; tab 2 or 3; tab 3; a complete production building selected; the selected
construction complete. The 5 s count real time. Pages also set a pulsing yellow highlight over a HUD widget (`HighlightItem`, alpha 0.1-0.4 at
0.4/s).

**Panel** (**Verified**, `TutorialGUI`): the lines (`Kenshi_TutorialTooltipPanel`, 25 px x the UI scale) stack up from the bottom of a top-left list
panel 0.130 x 0.463 of the screen, newest lowest; a new line flashes white, fading in 1 s. The name opens the window (`Kenshi_TutorialPanel`'s
`TutorialWindow`, at its layout place, the top-left corner) on the item's current page; the X, DISMISS and FINISH dismiss it. New game with a
fresh manager: three queued messages, "Hold middle mouse button to rotate the camera", "Use mouse wheel to zoom", "Now create your first character.
Use the 'Confirm' button when finished." (every new game of the process). The Tutorials window (F1) lists all 34 by title, pages read-only.

Meitou (`Tutorials.cs`, `TutorialPanel`, `TutorialCatalog`): as above, the file in the working directory; with no Obedient Slave job no box is drawn (engine choice; the original leaves a stale box, below).
Highlight targets (**Verified**, `_setHightlightCoords`; Meitou finds them by widget name): portraits `SquadPanel`, stats `NamePanel`, its bottom `StatsPanel` and its
"Power" / "Workers" lines, medical `MedicalPanel`, status `StatusPanel`, the bars `LifeBar{n+1}` (body 1, limbs 4, blood 0, power 1, materials 1 or 2 with a door,
condition 0 or 1 with a door), `SpeedButtonsPanel`, `TimeMoneyPanel`, `BuildPanel`, `BountyPanel`, `ShortcutsPanel` and its squad / stats / tech buttons,
`OrdersPanel`, the order buttons (commands), `JobsPanel` and the first job's X, the medic and rescue buttons, the management screen's tab 3 button and page,
the building window's `InputColumn`, the build window's list. Engine readings: the commands box spans the seven order buttons, the crafting items box is the
whole tab page, and a box follows its widget every frame;
the obedience job row (item 28, **Verified** `_setHightlightCoords` `FUN_140972a50` case 0x1c; field names KenshiLib 1ce4a16, **Observed**): the first entry of the Jobs panel's order list
(`OrdersPanel::orders`, the selected character's jobs in list order) whose Tasker's TaskData key is 187 (`_SLAVE_OBEDIENCE`, "Obedient Slave"); the box is that row's whole widget (the
`OrdersItem` at the same index in `ordersItemBox`). No such job (or no row at that index): the target widget is set to none and no coordinates are written, yet `startHighlight` (`FUN_140974260`) still shows the box and fades it in, and `update` (`FUN_1409767b0`) only ties its visibility to a non-null target, so the box pulses at the previous highlight's coordinates (**Verified**, decompiled). The original sets coordinates only when a highlight starts (and from the stats panel page's hook `FUN_140982b50`), not every frame.
"in a town" is a town radius holding a PC; the steal pointer (Meitou has none) is a selection over another faction's ground item.

### 8. Damage floaters

**Building damage number** (`FUN_14029d2b0`, **Verified**; wall `FUN_14029d560`, door `FUN_14029d690`): a blow on a building not yet destroyed shows `{1,num}` of int(f), f the clamped damage (door: clamp(2 blunt + 0.5 cut, 20, 60); wall: clamp((hit1 x 2 + hit0 x 0.5) x 0.5, 10, 60), 0.003 x f off its health fraction, destroyed at 0 with the Wwise event `Break`), only while the floaters option is on, at the struck object's creation point (a door's is its building's position: `FUN_140557280` makes each `doors` entry at the building's position and orientation) + (U(-20, 20), 15 + U(0, 10), U(-20, 20)) (`FUN_1409b1c80`, `rand()` scaled), one uniform grey, through the same floating-text factory (`FUN_14073faf0`, mode 2). Meitou: doors only (`FloaterKind.Building` at `Fixture.Position`, the building's, queued by `LockSystem`; the offsets in `DamageFloaters.Jittered`; walls take no damage here).

The options `floaters` (Off 0, Simple info 1 default, Full info 2; [settings](../formats/settings.md)) control the numbers that
float over a character when a blow lands. Tooltip: damage "and in brackets the amount of damage that was stopped by armour";
Full info "separate numbers for each damage type". Built at the end of `MedicalSystem` hit handling `FUN_1406508d0`
(**Verified**, decompile; label class `ScreenLabel`, creator `FUN_14073faf0`, fonts `Kenshi_FloaterFont_Small/Medium/Large`):

- **Gate**: setting above 0, and the hit character within squared distance 1.6e7 (4000 units) of the camera.
- **Amounts**: taken after armour, toughness and the global damage multiplier (cut, blunt, pierce, stun; stun is the armour's
  cut-to-stun part). The bracketed "stopped" amounts are armour only, before toughness and the multiplier: cut x cut reduction,
  blunt x blunt reduction, pierce absorbed by the flat defence.
- **Simple**: `N` = whole-number total of the four amounts (no part name), plus ` (-A)` with A the total stopped, when A is above 0.
- **Full**: the hit part's name, `": "`, then `C` = cut (cut + pierce when pierce is above 1) with ` (-a)` when its stopped amount
  is above 0; when blunt is 1 or more also `" + "`, `B` = blunt + stun and its own ` (-b)`. Numbers are truncated to integers.
- **Placement**: the label follows the character, 15 units above its node. Colour (0.9, 0.9, 0.9) by default (**Verified**, `FUN_1406508d0` end). Two tests follow, the second winning (**Verified**: `FUN_1406508d0`'s 6th argument is the attacker, whose position the blood direction is taken from; the other character is the part's owner `+0xe0`): green (0.11, 0.6, 0.11) when the ATTACKER's faction is a player faction (`+0x250` set) or the active squad's memory holds the short-term tag TEMP ENEMY (bit 4) on the hit character (`FUN_140678830`, [squad memory](dialogue.md#squad-memory)); red (1, 0.31, 0.31) when the HIT character's faction is a player faction (`FUN_1407916d0`) or the memory holds TEMP ALLY (bit 3) on it. So a player's character is red, a blow by a player green, a TEMP ENEMY green, a TEMP ALLY red, else grey. The memory is `+0x98` of the object at `+0x1d8` of `FUN_1407f5520(DAT_142134690)` (the active squad, `PlayerState.Squad`); Meitou reads the active squad's `SquadMemory` when the hit lands (`CombatSystem.FloatHit`). The label is only made while the GUI global `DAT_142133ae0` is set and the target's data `+0x1a9` flag is set.
- Wall (building) damage uses the same label and placement with a plain `{1,num}` number (`FUN_14029d2b0`).
- **Look and motion** (**Verified**, `ScreenLabel` update `FUN_1406ea9f0`, constants read from the binary): a plain MyGUI TextBox (template
  `Kenshi_TextboxStandardText`, so no shadow) on the `Dialog` layer, font from a table by the creator's 4th argument (0 `Kenshi_FloaterFont_Small`,
  1 `_Medium`, 2 `_Large`; `FUN_14157ff60`); a hit passes 1 when the option is Simple info, else 0. Its size is the text's plus 20 x the UI scale; its
  top left goes to the screen point of the anchor. The anchor rises in world space at the speed table's entry by the 5th argument (0, 4, 8 units/s;
  a hit passes 1: 4/s); past 8 units of rise the alpha is 1 - (rise - 8) x 0.25, and at 12 the label goes: 3 s in all. The rise adds the game's frame time (`DAT_142133798`, the frame time x the world's speed `+0x700`, `FUN_140788a00`), so a label stands still while the game is paused and goes faster at the fast speeds; Meitou the same. No healing floater exists
  among the callers of `FUN_14073faf0` (**Observed**). The stealth KO's "*Thunk*" / "Failed!" is another caller ([combat](combat.md#stealth-knock-out)). So is a harvest that gave nothing, "Failed" over the farmer ([farming](buildings-production.md#farming)).
  A shopper's purchase is another (**Verified**, `FUN_1409a14b0`, the call's arguments read by disassembly): `c.{1,num}` with the unit's price over the shopper, 15 units
  up, colour (1, 1, 0.6) at alpha 0.9, font 2 (`Kenshi_FloaterFont_Large`), speed 1 (4/s), only while the GUI's shown flag is set ([economy](economy.md)).

Meitou (`PlayerInterface.AddFloaters`): text, font, motion and fade as above; colour: red when a player's character is hit, green when one lands the
blow, else grey. No healing floater, as in the original. The shopper's price is `FloaterKind.Price` (`NpcTrade.Buy`). Floaters are drawn with the interface,
so one queued while it is hidden shows when it is shown again.

**Layer** (**Verified**, the install's `core_layer.xml`): floaters and speech bubbles are on `Dialog`, above `Wallpaper`, `Back` (name tags, task bars) and
`Overlapped` but below `Middle` (the HUD, `Kenshi_MainPanel`) and every later layer, so under the HUD and all windows, the map included. The option `floaters` gates
only the hit's numbers: of the label creator's callers only `FUN_1406508d0` reads it (`DAT_14213350c`; **Verified**, decompile). Meitou
(`PlayerInterface.AddFrameControls`): both drawn just above the name tags; Off hides the hit numbers and a door's damage number, the other texts show.
The original holds a hit's floater to 4000 units, not a harvest's "Failed" or the "Ate" label; Meitou's Fixes setting holds every floater to it ([optional fixes](../optional-fixes.md#floaters-across-the-map-2192)).
With the native Meitou HUD, whose docks are painted before the arranged controls, the name tags, labels, task bars, floaters and speech are painted
before the docks (`PlayerInterface.DrawGameUi`), so they stay under the HUD (#2163).

### Task bars

A progress task (lockpicking, training, ...; `ProgressBarTask`) of a player-faction character has a `FloatingProgressBar` (layout
`Kenshi_ProgressBarPanel`, [locks](locks.md#lockpicking-task_picklock-76-task_picklock_shackles-201)). **Verified** (decompile): every update the task
sets its fill and moves it to the character's position (`FUN_1403375d0`: Character vfunc 0x38 `getPosition`, the feet); `FloatingProgressBar::update`
(`FUN_1406e87c0`) projects that point (`FUN_1409b33f0`) and puts the widget's top edge there, centred on it (x minus half its width), so the bar hangs
under the character. Meitou: `StealthView.AddTaskBars`.

### Tooltips

Code: `UiTooltips` (data, layout), `TooltipRuntime` (hover runtime, item rows, HUD texts), `UiPainter.MeasureText`. Decompile of `kenshi_x64.exe`.

- **Classes** (**Verified**, constructors): `ToolTip` (`FUN_140920d10`) makes a `ToolTip` widget of 0.25 x 0.2 of the screen (floats 0x3e800000, 0x3e4ccccd), hidden, unless given a widget.
  `ToolTipFixed` (`FUN_140921440`, skin `Kenshi_GenericTextBoxSkin`, an anchor widget), `ToolTipInventory` (`FUN_140921510`, template `Kenshi_FloatingPanelLight` = `Kenshi_FloatingPanelSkin`
  holding a `Kenshi_GenericTextBox` inset 5 px), `ToolTipDynamic`, `ToolTipStatic` (empty `vfunc_8` / `vfunc_9`: it stays in its widget). Only the HUD builds a Fixed one (`FUN_14072d3b0`, anchor
  `TooltipPanel`), only the inventory code an Inventory one (`FUN_140716a40`).
- **User strings** (**Verified**, `ToolTip::vfunc_7` `140924290`): a widget's `tooltip_type` picks the content: 0 `tooltip_text` as one row (setter `FUN_140920fe0`; empty text shows none);
  1 `tooltip_size` rows of `tooltip_key_N` / `tooltip_val_N` (N from 0, **Observed**: the loop's start is not in the decompile); 2 `tooltip_data` a GameData record
  (`FUN_1409239d0`): its name, and for a TOWN or NEST record (types 13, 85) the town's name, `Faction:`, `Relations:` and the `Residents` rows (**Observed**; not the item tooltip); 4 `tooltip_data` a map
  place (`FUN_140922e60`, see [Map](#map)). Row text may start with an inline colour tag `#rrggbb` (the exe's static colours: `#afa68b` Main, `#140806`, `#492620` Title, `#59231a` Bad, `#bf4834` BadBright,
  `#a8b774` Good, `#444444`, `#777777`, `#14ffdc`; **Verified**, `FUN_14158a2a0` ...). `vfunc_4` (`140921bb0`) registers a widget for tooltips (**Observed**, not read in full). `ToolTipFixed`, `ToolTipStatic` and `ToolTipDynamic` are all built on `Kenshi_GenericTextBoxSkin` (**Verified**, constructors `FUN_140921440`, `FUN_1409217c0`, `FUN_1409216d0`); the plain `ToolTip` is given its skin by its creator (`FUN_1406e4f50`, **Observed**: the same). Type 2 is set only by the map marker builder (`FUN_14048e230` via `FUN_140921260`), whose markers Meitou tips as type 4 (the map's own rows).
- **Item tooltips** are not user strings (**Observed**: the only ToolTipInventory constructor is in the inventory code): the Item classes' `vfunc_79` write rows into the Inventory tooltip (below).
  A machine's input and output sections are inventory sections holding real items, so their stacks get the full item tooltip (description included),
  not just the name (**Observed**, issue #1040). Meitou: `MachineSlotView.Held`, the stack made as the item a take hands out.
- **Timing** (**Observed**, the original 1.0.65 in the Kenshi harness, a squad leader in a desert town on day 8, HUD and stats window
  open): no delay, not MyGUI's 0.5 s `ToolTipManager` wait. The Head bar's text, the ATTACK and TOUGHNESS rows' floating tooltips and
  the stats window's skill descriptions were up in the first screenshot, 4-5 frames (~0.17 s at 27 fps) after the pointer moved onto
  them. Once shown a tooltip follows the pointer; it hides when the widget under the pointer changes. Meitou: the topmost control under
  the pointer decides, a drag hides it; both UIs show it at once.
- **Layout** (**Observed**, `FUN_140922680`, `FUN_1409208d0`, `FUN_140920d10`, `vfunc_9`s). One row per line: a `PanelEmpty` holding a `Kenshi_WordWrapEmpty` EditBox (WordWrap, Static, MultiLine) with the key
  aligned Left Top and, when there is a value, a second one aligned Right Top. The row sits `0.025` (`0.04` for the Inventory one) x UI scale of the widget's width from the left; its width is the key text width +
  the value text width + 2 offsets; its height the taller text. The first row starts round(0.1 x widget height) from the top, the next ones round(0.01 x widget height) below the one before, and the panel ends round(0.1 x
  widget height) below the last row. `DAT_1421337f0` is the UI scale (it multiplies pixel sizes of 10, 16, 24, 200). Meitou takes the scale as height / 1080 and right-aligns every value to the panel's inner edge.
  The HUD's Fixed tooltip is built on the `TooltipPanel`'s first child, the parchment box (97.2 % of the panel height; **Verified**, the call in `FUN_14072d3b0` passes it to `FUN_140921440`), so its margins come from that box's size (7 px and 1 px at 1080 p) and the panel never gets lower than its own 72 px. Wrapping at the widget's width less the offsets is **Observed** from the row being the whole widget.
- **Placement** (**Observed**): `ToolTip::vfunc_9` puts the bottom right corner at the pointer, an axis that would go negative taking the pointer coordinate instead; `ToolTipDynamic` the same with the width of its
  widest row; `ToolTipInventory` sets the width to 0.17 x `DAT_141f1fb40` and puts the top left at the point it is given, which `ToolTipInventory::vfunc_6` (**Verified**, decompiled) takes from the inventory window holding the item: its top right corner, or the window's left edge less the tooltip's width when the tooltip would pass the screen's right edge (also seen in a base-game screenshot); `vfunc_6` shows it from the inventory's mouse-move hook; `ToolTipFixed` moves its anchor so that
  the anchor's bottom edge stays and the height is at least the anchor's. Meitou keeps every tooltip on the screen (engine choice), places the Inventory one beside its window as above, shown at once (at the pointer if no window holds the item), and the Fixed one at `TooltipPanel`'s left and
  bottom edge (`position_real` 0.3198, 0.7130, 0.2083 x 0.0667), and draws a Static one inside its own widget (`AIToolTip`).
- **Skins:** Faithful: Floating `Kenshi_GenericTextBoxSkin`; Inventory and Fixed `Kenshi_FloatingPanelSkin` with `Kenshi_GenericTextBoxSkin` inside (inset 5, resp. 97.2 % of the height as the layout's `TooltipPanel`),
  rows in `Kenshi_StandardFont_Medium` measured with the painter's resource-font measuring; the exe's static tags become the palette's Main, Secondary (`#140806`), Title, Bad, BadBright, Good and Greyed, so a palette mod (Dark UI) stays readable (engine choice). Meitou UI: the same rows on one `rust` plate (radius 10, drop shadow; [Meitou UI](../meitou-ui.md)), colours of the kit
  (Title paper-light, Bad / BadBright bad-bright, Good good, Main and the rest main, greys greyed-bright).
- **Item rows** (**Observed**, `FUN_1407ae130`; weapon `FUN_1407b2a20`, armour `FUN_1407a1650`): the name, ` (N)` after it for a stack (Title); `Buyback`; a kind marker `[Ammunition]` (item function 16), `[Research Artifact]`,
  `[Unique]`, `[Book]` (13), `[Food]` (3), in that order (**Verified**, `FUN_1407ae130`). `[Research Artifact]` is the ITEM record's bool `artifact` (read by the item constructor
  `FUN_14075faf0`) and `[Unique]` the item's own flag (`+0x12a`, loaded from the save's `unique`, `FUN_140761550`, written by `FUN_1407609e0`); both in the `Special` colour (static string
  `DAT_141f493b0`, the tenth tag string, **Observed**: #14ffdc), independent of the item function (Meitou: `ItemInstance.Unique` to the tooltip, `Cyan`). `[Unique]` is written there alone (the text's one use in the exe, **Verified**):
  a weapon, armour, crossbow, prosthetic, bag or blueprint has its own function and never shows it, flagged or not (#3981). For function 15: `Possibly Edible`
  (Good), `-Only for:` (Title, label and value; **Verified**) and then, as for food, `Nutrition` and `Ingredients` (the function-3 block's shared tail has no function test, **Verified**
  `FUN_1407ae130`). `-Only for:` lists the RACE records (type 7; the loop's order is the record store's, **Observed**) whose `special food` list holds the item (`FUN_14042ed30`), a race group
  whose races are all listed named once (the group's name, at its first listed race) and otherwise each race by its name, joined by ", ", with one line break inserted before the first name that
  would take the text past 25 characters (Meitou: `SpecialFood.EatenBy`). For food `Nutrition` `{n} nu` (the item's current charges +0x118, truncated; the
  constructor `FUN_14075faf0` sets them to `charges`) and `Ingredients` (the names of the record's `ingredients` references that resolve, joined by a 2-char separator, read as ", "; the row
  shows with an empty value for raw food, **Observed** in the 2026-10-22 vanilla Thinfish screenshot: `Nutrition 10 nu`, `Ingredients`), both without a leading `-`; `Stolen from:` the `ownedby` object's name when it is a character (Bad; "Stolen from: Barman", **Observed**, [economy](economy.md#fencing-stealing-and-smuggling)), the name of its faction when it is another object, `Stolen` when the handle is null (`FUN_1407a0ea0`, **Observed**, decompile); for ammunition
  (`item function` 16, **Verified** by disassembly of `FUN_1407ae130`) `Damage:` with the item's quality (`+0x11c`) x 0.01 then `x`, and `-Shots` charges left / full charge
  (`+0x118` / `+0x114`, KenshiLib 1ce4a16), both Main (Meitou: the same rows); `Weight` as `{unit} kg`, for a stack `{N} x {unit} kg ({total} kg)`; `Value` and `Sell value` (`c.{n}`, the trader factor after it as ` (+N%)` / ` (-N%)` in Bad; `FUN_14079e7a0`; one unit's price, also for a stack: **Verified**, both call the item's slot 81 (vtable +0x288) with the sell flag 0 / 1, the unit price, never slot 82, the stack's); `Avg. Price` and
  `Price mark-up N%` for a `trade item` ITEM (`Item+0x128`, KenshiLib 1ce4a16; **Observed**, disassembly): Avg. Price `c.{n}` is `ItemValue` at the item's slot 87 level (0 for a plain item) with the category rows, no manufacturer, i.e. the base value with no town or trader factor (vanilla Hashish: Value, Sell value and Avg. Price all c.144 outside a trade, owner screenshot 2026-10-24), and the mark-up, only with a trader (`FUN_14070d170`), is int(town market factor × trader factor × 100)%, in Bad (`#59231a`) or, below 1, Good (`#a8b774`) (the globals `DAT_141f492c0` / `DAT_141f49310`, set by static initialisers); for ITEM records that are not food or ammunition `Charges` a/b when the maximum is above 1 and `Quality` n/100 when not 1. Labels carry a leading `-` (`-Weight`, `-Value`,
  `-Shots`, `-Quality`, ...; **Observed** from the string builders and the `-Weightless` burden rows). A weapon lists its class (`Katana` / `Sabre` / `Blunt weapon` / `Heavy weapons` / `Hacker` / `Crossbow` / `Polearm class`),
  `Cutting damage`, `Blunt damage`, `Blood loss`, `Armour penetration` (when not 0), `Attack bonus`, `Defence bonus`, `Indoors penalty` / `bonus` (Bad when negative, Good when positive, none at 0), the `Damage vs`
  robots / humans / animals / race rows, a `----------------` rule (#444444), then `Weight` as whole kg and the prices; no grade or quality row (**Verified**: the strings `FUN_1407b2a20`
  references).
  **Signed percent rows** (**Verified**, `FUN_14079f650` and the weapon tooltip's call sites, disassembly; constants read from the exe): key `#140806` + `-` + the translated label; value
  N = (int) of the float passed (truncated toward zero), skipped when N is 0; N > 0 `#a8b774` `+N%`, N < 0 `#59231a` `N%` (`{1,num}` formats N). Inputs, in this order:
  `Armour penetration` = `armour penetration` x 100 (its own skip at 0); `Damage vs robots` / `humans` / `animals` = (`robot` / `human` / `animal damage mult` - 1) x 100, always
  attempted; then per `race damage` reference of the WEAPON record, in list order, that resolves: `Damage vs {race name}` (label, a space, the record's name) = v0 - 100.
  So a multiplier of 1.005 or a v0 of 100 gives no row. A weapon's grade is its model (`material sid`), whose name the base game's tooltip shows on its own line under the item's name (**Observed** by the owner in game; Meitou colours it as the `[Model #]` row below) and crafting recipes put before it (`Mk I Fragment Axe`). Armour lists `Light` / `Medium` / `Heavy Armour Class`, the material, `{n} Grade`,
  `[Weather Protections]` (Main; only when the piece has weather kinds) with a row per kind in kind order, `-Duststorms` / `-Acid` / `-Burning` / `-Gas` / `-Rain`, any other `-None` (`FUN_140796480`) and the piece's one `weather protection amount` as int(x 100) `%`, both Good, between the weight and the prices (**Observed**, decompile), the cut / blunt / harpoon resistances and the part coverage (`FUN_1407a1650`, `FUN_1407a33a0`). Map items add `[Right-click to learn new map locations]` and `Towns:` (`1407b4e50`).
  Value rows' key colour is `#140806` normally and `#afa68b` when `FUN_140710e10` returns non-null (a trade window?).
  The second tooltip function (vtable +0x280; `FUN_14079f4d0` for most items, crossbow, prosthetic, container and blueprint overrides alike; **Observed**, decompile) adds one row after all of the above: the record's `description` in `#140806`, no blank row before it. A weapon's (`FUN_14079fe80`) adds the description, a blank row, `[Model ## {model}]` (MyGUI prints `##` as `#`) in the weapon's grade colour (`FUN_1401625c0`: level below 16, 36, 51, 66, up to 80, above 80; six colours), then with no crafter `[Manufactured by {company}]` (#afa68b) and the company's `company description` (#140806), or `[Crafted by {1}]` and `Crafted by the smith {1} of {2}.` (level below 45) / `A masterful weapon crafted by the renowned smith {1} of {2}.`; armour's is `FUN_1407a33a0`.
  Shackles (`LockedArmour`; **Verified**, disassembly of the 1.0.68 exe): the first tooltip function (`FUN_1407a4ec0`) prints the armour's rows, then
  `State:` (#afa68b) with `Broken` (#a8b774) when the lock or its owner is broken (`FUN_140297d60`), else `Locked:` (#59231a) and the lock's
  `lvl {1,num}` (#afa68b) when it is locked at level 1 or more, else `Unlocked` (#a8b774); `Strength:` with `lvl {1,num}` of the lock's hardness,
  truncated (both #afa68b), unless broken; and last one row: the record's `description` (#140806), `. ` and a sentence, "This item is broken and
  can be freely removed at any time." or "This item is unlocked and can be freely removed at any time." (#a8b774), and while locked "This item is
  locked in place and cannot be removed. You can try to pick the lock, find a saw, or use brute strength." when equipped (`Item::isEquipped`
  +0x129), else "Warning: Once this item is locked in place it cannot be removed!" (#59231a). Its second tooltip function (`FUN_1408a9d60`) returns
  at once, so shackles have no `[Skills]` rows, separate description or crafter block. Meitou: `TooltipRuntime.AddLockRows` from the item's
  `ItemLockView`.
- **Meitou item rows:** name and stack count, armour's `Faction Uniform:` row (`ItemInstance.Uniform`), `Buyback` while moving the item back would undo a transfer of the open trade (` ({1,num})` after it with those units when the stack holds more), the grade line right under it (a weapon's model name in the `ItemGrade` colour of its `level`'s grade, armour's / crossbow's / prosthetic's `{n} Grade`; a brief tooltip puts the model before the name instead), the kind markers (`[Ammunition]`, `[Research Artifact]`, `[Unique]` on a general item only, `[Book]`, `[Food]`, `Possibly Edible` with `-Only for:`), food's and special food's `Nutrition` and `Ingredients`, `Stolen from:` with the robbed character's name while that character is in the world, the faction's for a mark naming only a faction (standing for the original's non-character owner), else `Stolen` (a storage's and container's items marked for the owner faction, `HeldItemTheft.OwnerOf`), for a weapon the class, `Cutting damage`, `Blunt damage` (the
  stats' multipliers as two decimals, **Observed** reading), `Blood loss` (the record's bleed multiplier), the signed percent rows (`Armour penetration`, `Damage vs`), the attack, defence and indoors modifiers and the weight in whole kg;
  for armour the weight class; for a prosthetic (`FUN_1407a9080`, **Verified**) its grade (from its `level`), `-Max HP`, `-----STATS-----`, a row per stat multiplier not 1 at that level as int((m - 1) x 100) `+N%` / `N%`, `-Unarmed damage bonus` when not 0 and a `----------------` rule (Buyback and Stolen marks sit after the grade); the weight; `Value` and `Sell value` with the mark-up while trading (none on a buyback price, an exact refund), outside a trade the prices with no trader (no town or culture factor); `Avg. Price` for a trade item and, while trading, its `Price mark-up`; `Charges` and `Quality`
  as above (quality whenever it is not 1: a new ITEM carries its record's `quality`, **Verified** `FUN_14075faf0` line "quality" read for record type ITEM, default 100 for the other kinds; base-game ITEMs are 1 except 20-100 on some tools and kits); last, every non-armour item's description, and a weapon's model, manufacturer or crafter rows (the model's colour by the six weapon level bands above; Meitou has five grade colours, Specialist and Masterwork share the last); then, Meitou's own, a blank row and the mods line (GreyBright, `RecordModsText`, `GameDatabase.ModsOf`, load order, not the core files or translations): `Mod: {1}` for a record a mod made, `Mod: {1}, changed by: {2}` when other mods change it too, `Base game, changed by: {1}` for a core-file record mods change (a string id ends in its maker's file: `549-gamedata.base` Samurai Boots, which Expanded Vanilla Armor changes, is base game); none for an untouched base-game record. Interface > Show mod information (`UserConfig.ShowModInformation`, on by default) hides that line. Interface > Item comparison (`UserConfig.ItemComparison`, off by default): hovering an unequipped wearable item whose matching slot is filled shows a second tooltip of that worn item headed `Equipped`, always to the right of the hovered item's tooltip (`hovered`, then `equipped`, whichever side of the item window the pair takes); holding Shift also shows it while off. Interface > Comparison deltas (`UserConfig.ItemComparisonDeltas`, on by default) adds the signed difference on each shared number row (`1.20 (+0.15)`), from the stats the rows are built from; green when the hovered item is better for that row, red when worse, no colour on price rows; a price difference shows only when both tooltips use the same prices (plain, or both marked up); weight, accuracy deviation, reload time and required skill treat a lower number as better; indoors bonus and indoors penalty compare as one row; a difference takes the finer of the two rows' decimals and a zero one is left off; a weapon compares the back weapon when it fits the back upright and the back holds one, otherwise the hip weapon when it fits the hip; loot, stock and storage compare against the inventory owner, a viewer's own inventory against that window's character; hovering an item the character already wears shows no comparison, in the trade window too. With the option off (and Shift not held), item tooltips and their mod lines stay as they are. **Not shown (Unknown data or format):**
  the grade-scaled skill lines (armour's other rows: `ArmourTooltip`, [Item tooltip](#6-inventory-trade-dialogue-build)).
- **Backpack rows** (CONTAINER, `FUN_1407aa090`, **Verified** decompile; constants and colour tags from `.rdata`): the name (Title), then ` (` + `empty` + `)` when its inventory
  (vfunc `0x160`) holds no items; `Buyback`, `Stolen`; `-Weight` `{1,num} kg` (#140806 both) of int(vfunc `0x248`, the shared getter of Item `+0x120`): the bag's own weight,
  without its contents (**Verified**: the section sum below adds them apart); the prices; `------------` (12 dashes, no tag); `-Encumbrance reduction` (Good) `{1,num}%` (Title) of
  int((1 - `encumbrance effect`) × 100), the field read as 0 when not positive; `-Combat skills bonus` (#140806) only when the int is not 0, `{1,num}` Bad or Good `+`;
  then `-Athletics effect`, `-Combat speed effect`, `-Stealth skill effect`, `-Dodge skill effect` (Main) from `athletics mult`, `combat speed mult` and twice `stealth mult`
  (negative read as 1), each `FUN_14079d450`(v, 1): `{1,num=fix,p=2}` + `x`, Bad below 1, Good above, Main at 1. The description follows (second tooltip function).
  Meitou: `ContainerRows`, the name suffix by `BagItems`, the weight `weight kg`.
- **Section weight** (`FUN_140749160`, **Verified** decompile): a section's weight (`+0xb0`) is the sum of its items' vfunc `0x250` (count × `+0x120`); a CONTAINER (type `0x2e`)
  adds its contents (`FUN_1407473d0`, the sum of its inventory's section weights) times `encumbrance effect` only when the section is named `backpack_attach`, in full anywhere
  else (main grid, a storage, the ground, a bag in a bag); then × the section's multiplier `+0xac`. The item on the mouse still counts in the section it was lifted from
  ([Holding an item](#6-inventory-trade-dialogue-build)). Meitou: `ItemInstance.Weight`, `Inventory.ContentWeight(HeldItem)`.
- **HUD texts** (**Verified**, the type 0 setter's callers `FUN_14072b540` and `FUN_14072d3b0`): per widget `OrdersBlockButton` (defensive mode, "gain 20 to his melee defense skill"), `OrdersHoldButton` ("HOLD POSITION ..."),
  `OrdersPassiveButton` ("In non-combat mode ..."), `OrdersChaseButton` (the Jobs toggle: "If this is disabled then the character won't do any of the jobs listed."), `OrdersTauntButton`, `OrdersRangedButton`,
  `OrdersSneakButton` (two strings joined by a line break), `OrdersMedicButton`, `OrdersRescueButton`, `OrdersProspectButton`, `ShortcutInventoryButton` ("Open character inventory"), `ShortcutStatsButton` ("Open
  character status window"), `ShortcutMapButton` ("Open world map"), `ShortcutTechButton` ("Open research window"), `ShortcutSquadButton` ("Open squad management window"), `ShortcutHelpButton` ("Open help window"),
  `BuildButton` ("Opens the BUILD menu ...") and the floor arrows (the texts name Page Up / Page Down). The texts are in `PlayerInterface.HudTips`; they all show in the Fixed tooltip. The wording of "Pause Game", "Normal
  game speed", "Faster game speed" and "Fastest game speed" is no tooltip: it sits with the key binding names of the controls list (`FUN_1403f0260`, **Observed**), and `FUN_14072d3b0` sets no text on the
  `TimeSpeedButton`s (**Verified**: it makes nine text tooltips, those above); the speed buttons have none. Which tooltip the Chase widget's caption belongs to is **Observed** from its Jobs binding.
- **Status tooltips:** a selected building's header word gets the building classes' texts (`vfunc_114` of the storage, production, farm and turret classes: "Building is in good condition.", "This machine is currently under
  construction.", "This machine has broken down as a result of damage. Send one of your engineers to repair it.", the farm and machine "Output full" / water / harvest / power texts; **Observed**, a title followed by its text
  in the exe's strings, Meitou uses them for every building). The door's `Security:` row: "The door is locked and will keep out intruders." / "The door is unlocked."; `Open/Close:` of a broken door: "It will no longer
  close and needs to be repaired." (`FUN_140304120`; the other door texts need door condition, which Meitou does not model).
- **Medical tooltips** (`FUN_14088a8f0`, **Observed**; each row's text goes on its `LifeBarNTooltip` widget, the health word's on `HealthText`):
  - Blood: "Racial bleed rate multiplier: x{1,num=fix,p=2}" (the race's `bleed rate`), Bad above 1, Good below.
  - A part, with h its health (+0x40), d a pending amount (+0x48), s the stun (+0x44) and m the maximum: h + d - s at or below -m: "Your {1} is totally destroyed." +
    " It's probably the reason you are dead." for a `death` part, else " Lucky it's not something you need to live."; h + d below 0: a `death` part above the KO
    point "This is a dangerous wound and is getting worse. Get some medical attention fast.  Death at {1}" (-m), while unconscious (`FUN_14028dda0`, taken)
    "This is a dangerous wound ... If you can regain consciousness before it goes below {1,num} then you could save yourself.\nIf it goes below that then you
    will have to hope you get rescued by somebody else.\n" (KO point, Bad) + "You will die at {2}"; at or below the KO point "This is a critical wound. If it
    doesn't get medical treatment you will die."; another part "This wound is getting worse. You need first aid.", replaced for a robotic one (`FUN_140643a70`)
    by "This limb is severely damaged and in need of repairs. Luckily though skeleton limbs don't degenerate."; from 0 and more than 20 short of m: "Your {1}
    needs bandaging." (robotic non-vital) or "Your {1} needs bandaging, it's slowly getting worse."; within 5 % of m (m × 0.95 - s ≤ h + d): "Your {1} is
    okay." (d + s ≤ 5) or "Your {1} is in the process of healing.", then, wear (+0x50) above 5, the wear lines (up to 40: "You have {1} points of wear damage,
    this detracts from your max health and can be fixed at a Skeleton Bed.", else "... The manual recommends you find a Skeleton Bed for maintenance.", Bad);
    else "Your {1} needs bandaging, but it's not urgent.". Then with 0 < h + d - s < 60 a line: "Your stats will be negatively affected." (`death`), "Your movement
    speed will be negatively affected." (leg), "Your combat and manual labour skills will be negatively affected." (arm); a leg when `FUN_140883fa0` is false "You
    won't be able to kick."; a lost limb's text becomes "This limb is gone forever.".
  - Hunger: the Hunger Rate rows (`FUN_14088a2b0`, below) first, then the sentence as a row of its own (**Verified**, decompile; Meitou does both). With h the hunger (+0x60; "food stored": the stomach store +0x64 above 0): h > 2 "You are well fed and currently have no problem."; 1 < h ≤ 2 "You are suffering from malnutrition, Your stats and
    strength will be affected, you need to get some food as soon as possible. Stat penalty is {1}" (`FUN_1406457e0(medical, 3, 1, 0)`: stat 3's hunger term only, `x` suffix, Bad), with food stored "You are
    suffering from malnutrition, but you have food so you are recovering. Stat penalty is {1}"; h ≤ 1 "You are starving to death. Get some food fast. When the red
    bar goes below {1} you will pass out. When it reaches zero, you die." ({1} = (int)(`FUN_140657620(medical, 1.0)` x 100), the empty-stomach starvation point), passed out (`FUN_140644320`) "You have passed out from starvation. You're all alone and
    going to die. Nobody cares." (squad under 2) or "... One of your squad mates will have to feed you or you're going to die.", with food stored "You are slowly
    recovering from starvation." / "You have passed out from starvation. You have food though, so hopefully you will recover."; skeletons "Skeletons don't need to eat.".
  - Health word / tooltip: Dead "Gone forever. RIP."; BEING EATEN ALIVE!! "Something is eating you alive! AAAAAAHHHHHHHHHH!!"; Dying "If you don't get medical
    attention, you will die." or, blood at 0 with a destroyed limb, "Severe limb damage has now led to critical blood loss. You will die without medical attention.";
    Unconscious (N) / Rebooting "Knocked out cold."; Recovery coma "You've suffered too much damage. You won't be getting up again until all critical body parts have
    recovered above 0."; Playing dead... "This person has regained consciousness but is staying down, waiting for all the enemies to leave the area."; Blood loss KO
    "Unconscious from blood loss. It will recover over time, bed rest will help."; Bleeding out "Unconscious from blood loss and bleeding to death. Hope that the
    bleeding stops before it's too late."; Crippled "Your legs are incapable of supporting you."; Crippled arm "Your sword arm is crippled and you are unable to
    fight."; Critical "Critical injuries will continue to degenerate without medical attention."; Limb trauma "One or more limbs have been seriously crippled by
    critical injury."; Staying low "You are staying down, hoping to avoid drawing attention."; Starving "You are starving to death. Get some food fast."; Bleeding
    "Losing blood, will collapse if blood goes below 0."; Disguise Blown! / Discovered! with "Cooldown {1,num} second(s)"; Hungry "You are hungry and suffering from
    malnutrition. Your stats and strength will be affected, you need to get some food as soon as possible.", Malnourished "... but you are fed and slowly
    recovering. Your stats and strength will be affected until you recover fully."; In Disguise "You are currently disguised as {1}"; Slightly Injured, Wounded
    and Normal "You are kind of healthy for now.".
  - Health word choice (**Verified**, `FUN_14088a8f0` decompile; medical offsets as in [character-stats](character-stats.md)). The part rows first fold a severity w (max over
    the parts): 1 a non-vital part destroyed (H + D − S ≤ −Mx; only from 0), 2 a part not destroyed with H + D < 0, 3 such a vital part below the KO point. Then, first match:
    dead (`+0x164`) Dead; being eaten (Character `+0x279 & 7`: set to 7 by the being-eaten virtual `FUN_1404356f0`, counted down by one per character update
    `FUN_1405d00b0`, cleared by the constructor) BEING EATEN ALIVE!!; blood (`+0x70`) ≤ 0 with w = 1 Dying (the blood-loss text); w = 3 Dying; KO timer (`+0xa0`) > 0
    `Unconscious (N)` / `Rebooting (N)`, N = (int) timer; unconscious (`+0x161`) with the coma flag (`+0x162`) and w = 0 Recovery coma; posture 3 Playing dead...; blood ≤ 0
    while unconscious: bleed rate (`+0x78`) > 0 Bleeding out, else Blood loss KO; a status title at `+0xf0` / text `+0x118` while `+0x148` is 2, 3 or 4 (not
    built); posture 2 Crippled; right arm not working (`+0x165`) while conscious Crippled arm; w = 2 Critical; w = 1 Limb trauma; posture 1 Staying low; hunger (`+0x60`) < 1
    Starving; bleed rate > 0 Bleeding; the `+0xf0` status otherwise; then the character's slave/disguise record (Character `+0x1a0`, its `+0` the slave state of
    the save's `slavestate`, `+0x100` the disguise level, `+0x108` the faction disguised as, `+0x110` the discovery cooldown in seconds): slave state above 1 or level above 0,
    with the cooldown above 0: Disguise Blown! (state below 2, "You've been discovered, somebody has seen through your disguise.") / Discovered! (escaped slave, "...noticed that
    you are an escaped slave."), both Bad, the tooltip plus "\n" and a Main `Cooldown {1,num} second(s)` with (int) cooldown; cooldown 0 and level above 0.6 (`FUN_1407c0520`)
    In Disguise, tooltip "You are currently disguised as {1}" with that faction's name (empty without one); the worst-part fraction (`+0xa4`) < 0.7 Wounded; hunger < 2: Hungry, or Malnourished with
    food in the stomach (`+0x64` > 0); fraction < 0.9 Slightly Injured; else Normal. Colours: Main (`#afa68b`) for Playing dead..., Staying low and In Disguise; none for
    Recovery coma, Limb trauma, Bleeding, Wounded, Slightly Injured and Normal; Bad for the rest. Alive, in a bed (state 1) whose object is of class 6 (not a repair bed) and whose
    rate (its slot `0x3c0`) is above 1, "\nRecovery rate: {1}x" (plain number) follows any tooltip.
  - Meitou (`TooltipRuntime`, `HudPanels`): the Blood row; the part texts and arrows (the tests above, with the KO
    point of every shown character, `HudView.KoPoint`) with the wear lines and a stump's lost-limb text, without the kick line (d is the bandage's pending healing); the hunger texts
    without the stomach store (malnourished takes the Hungry word's sentence, starving the Starving word's, without the stat penalty and the pass-out
    threshold); the health word by the choice above (`HudPanels.HealthWord`; the fraction is `BodyStatus.WorstPart`, every part with stun and
    rig in, **Observed** from `WorldPublish.cs`) and the bed's recovery rate (the bed's healing factor, `BodySystem.BedRecoveryRate`) and the disguise words ([disguise](perception.md#disguise)), without the `+0xf0` status. With Fixes "Dying only while bleeding" (`PlayerInterface.FixDyingLabel`, on in Meitou) the blood-loss Dying also needs bleeding > 0: blood
    without bleeding recovers on its own, so such a character shows the next match (its KO time, or Blood loss KO).
  - Meitou UI only (engine feature; the Faithful UI keeps the texts above): each row's tooltip ends with the character's thresholds in grey
    (`TooltipRuntime.BloodLimits`, `PartLimits`, `HungerLimits`; the numbers cast to whole numbers, rules in [character-stats](character-stats.md#blood-and-ko)).
    Blood: "Unconscious below {1}, dead at {2}." (`HudView.BloodDownBelow`, -capacity). A vital part: "Vital part. Knocked out when hit below 0,
    down for good below {1}, dead at {2}." (KO point, -M). An arm "If damaged or lost, may prevent certain actions.", a leg "If damaged, may slow
    running or prevent standing.", "Robot limb." before either when robotic, then "Not fatal. Can be cut off below {1}." (-M) when a blow can cut it
    off (`HealthPartView.Severable`), else "Not fatal."; none on a stump. Under a non-stump part's thresholds, `TooltipRuntime.PartArmour` adds the
    combined worn armour protecting that part (`HealthPartView.Armour`, from `ArmourStack.ForPart`: overall coverage, expected blunt, cut,
    cut-efficiency when below 100%, and harpoon resistances with the full-stack maximum in parentheses when partial coverage raises the whole
    number, plus each covering piece in worn order; "No Armour Coverage" in grey when uncovered on a non-animal). Hunger (the text tooltip): "Stat
    penalty below {1}, passes out below {2}, starves at 0." (200, `HudView.StarvationKoPoint` x 100), without the middle clause when that point is at or below 0.
- **Stats line tooltips:** the HUD stats and extended lines' row tooltips are described under [section 4](#4-hud-mainbargui) ("Stat tooltips").
- **Other users:** the Overview's AI tab options (a Static tooltip in `AIToolTip`), map places (type 4), trade and inventory items.
