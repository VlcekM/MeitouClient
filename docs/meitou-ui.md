# Meitou UI kit

Design reference for the Meitou UI mode ([native-ui](native-ui.md)): the game's materials (rust,
worn paper, charcoal button plates, Exo 2 SemiBold, `kenshi_colours.xml`) as floating plates with
soft corners, used by the Meitou title, settings, tooltips, the native GPU in-game HUD (`HudComposer`, `MeitouUiRenderer`, `KitCanvas`), the native floating Stats window (`MeitouStatsWindow`), the native Overview window (`MeitouOverviewWindow` with Map, Faction, node-based Research tech tree, Crafting, Squads, Dialogue, and AI tabs), the native Inventory/Container windows (`MeitouInventoryWindows`), the native Prospecting window (`MeitouProspectWindow`), the native Build Mode interface (`MeitouBuildWindow`), and the remaining in-game screens and overlays (`MeitouDialogueWindow`, `MeitouMessageBox`, `MeitouContextMenu`, `MeitouPauseMenu`, and `MeitouMyGuiScreens`). `OwnWindowAnchor` tracks the native Left Inspector's live top edge. Modding reference: [meitou-ui-modding.md](meitou-ui-modding.md). Values: [tokens.json](meitou-ui/tokens.json). Live
components: [reference/](meitou-ui/reference/) (web, React 18): run
`tools/scripts/meitou-ui-textures.ps1` once (crops the textures from the install into git-ignored
`reference/textures/`), then open `reference/index.html`. Online copy (private):
https://claude.ai/artifact/U49EczXEMYKM29AyPSGJPm.
The project site ([site/](../site/), Astro + nginx container) uses a texture-free web variant in
`site/src/styles/meitou.css`: same tokens, plates/paper/buttons drawn in CSS, no sprites.

## Surfaces

| Surface | Build | Text |
| --- | --- | --- |
| Plate (windows, tooltips, dialogue, clock) | `rust` under `plate-tint`, 1px `plate-rim` inset, `radius-card`, `plate-drop` | `main` |
| Paper card (cards, primary action, save card) | `paper-inner` stretched whole, `paper-border` inset, `radius-card` | `secondary`, see below |
| Button plate (buttons, selected settings, toggles, pins) | Button1Skin 9-slice (6) at 70% brightness, clipped to `radius-btn`; raised skin at 85% on hover, pressed skin for a press, selection or toggle | `main`, `paper-light` on hover, selection or toggle |
| Message banner | MessageSkin (caps 82 / 53), square | `secondary` |
| Slider (`SliderLook`, every Meitou slider; `UiTokens` names) | groove 10 tall: `12,10,9` at 94%, `PlateRim` rim, 2px top shadow, bronze fill `112,92,66` at 65% up to the knob, `PlateRim` notch at the default; knob 13×22 raised button skin (slice 3) with a centre grip line and a `Main` 35% rim, brighter with a `BrassLight` rim on hover or drag; `<` / `>` button steppers 22; value box `14,12,10` at 90%, `PlateRimSoft` rim. The settings window and photo mode (MyGUI controls, `SliderControls`) draw it square with an 11×18 knob, no steppers | `Main`, `PaperLight` while active |

- Never stretch the uncropped GenericTextBoxSkin: its 5px alpha rim (insets L5 R5 T5 B4) reads as a
  halo. Use `paper-inner` and draw the edge (2px `paper-edge`, 1px faint line, 10px `paper-wear`).
- Text on paper takes GenericTextBoxSkin's text colour (else the palette's Secondary) while its sRGB luminance differs from the paper crop's
  alpha-weighted mean by 0.25 or more, else whichever of `secondary` and `paper-light` differs more. A UI mod that darkens `Kenshi_UI.png`
  but keeps the ink stays readable. **Observed** (sampled from the atlases): game paper 0.44 (dark ink kept), Dark UI (workshop 1200632417) 0.11
  with its grey Secondary at 0.46 (kept).
- A tooltip on the plate draws each tone in the plate's colour of it (`TooltipRuntime.PlateRgb`: Bad `bf4834`, Title `d9ceb8`, Grey `777777`,
  Cyan `c4a062`, Good `a8b774`, the rest `afa68b`), the rows' own tones and the inline tags of the original's tooltip colours alike; other
  inline colours are drawn as written.
- The MyGUI windows Meitou UI draws itself (`MeitouMyGuiScreens`: feedback, tutorials, trade, level editor, debug windows) colour a text box
  from its inline colour tag, else its `TextColour` property (the layout's or a binding's, as the classic painter reads it), mapped onto the
  dark well by `MeitouPanelHelpers.DarkInkFor` (the palette's Bad as BadBright, Good, Title as brass, Greyed, dark ink lifted to Main).
- Only the surface painted last under the pointer shows its tooltip (`KitInput.TopSurface`, kept from the last frame). A dock or window registers
  its hit area (`RegisterHitArea`, `RegisterOverlayHitArea`) before drawing its contents, which covers whatever was painted under the pointer
  before it; code painting faithful controls reports them with `KitInput.CoverWith` (a context menu's plate with `Cover`). A frontend dialog
  covers the whole screen; the HUD edit mode shows no tooltips.
- `MeitouUiRenderer` rounds every rect's edges (rects, plates, wells, 9-slices, sprites; not shadows, lines or rotated icons) to whole framebuffer
  pixels, a non-empty side at least 1px: at a fractional HUD scale an unsnapped edge draws part-transparent and abutting pieces show a seam.
- One paper (primary) action per screen; everything else is a plate.
- No window frames. Plates float over the world; behind a stack that must read over the scene, a
  vignette: `radial-gradient(ellipse 620px 470px at 4% 100%, rgba(8,6,5,.93) 25%, rgba(8,6,5,.6) 55%, transparent 80%)`.

## Layout and states

- Radii: buttons/tabs 7, cards/windows/tooltips 10, portraits/badges 4, bars/items 3.
- Main menu (1600×900): compact stack 286 wide, 48 from left, 32 from bottom; crisp parchment Continue card (50 tall, 4px corners, tight drop shadow and weathered edge, katana ornament on top, bordered ENTER chip, single `Save | Day N | M members` line), 9px visual gap above the dark rust backing plate (`MenuArt.WindowSurface`, 6px pad) housing the 5 forged square-cornered buttons (New game, Load game, Options, Credits, 1px divider rule, Exit; Import game is merged into Load game) 31 tall 3 apart with 1px rims and top inner bevel highlight. Icon column 20, label at 40; menu sprites fit an
  18×16 area (not upscaled) and centre by their visible pixels (alpha ≥ 40, stray blobs from
  neighbouring sprites dropped), not by the transparent padding of the atlas crops.
- New game dialog (`MeitouNewGameDialog`): 1080×660 floating rust plate rendered natively on `KitCanvas` in Meitou mode (`MyGuiScreenHost` omits `"new-game"`), scaled at the same 16:9 unit density as `MeitouLoadDialog`. Left column has a live searchable, scrollable list of all starts, the custom start generator first; right column shows the chosen start's Difficulty/Cash/Play Style chips and scrollable description above always-enabled Advanced settings (7 difficulty sliders, `Bandits loot the player` and `Easy prospecting` with inline summaries, Reset defaults, and a detailed explanation box). The custom start (`MeitouCustomStartPanel`) puts Start setup and World settings on two tabs: start-wide Cash, Tech Level (Default or 1-6) and Start town on top, then a squad bar (switch, Add, Copy, Remove up to the max squad size) where each character has its own Quality (armour grade; weapon model shown underneath), a searchable Skills grid (33 sliders, All and Reset all affect only that character, left end keeps the roll), and searchable Inventory pickers for Race (the playable races and the animals), Weapon, Sidearm, Crossbow, Head, Shirt, Body, Legs, Boots and Backpack (wearable slots filter to the chosen race; an animal's weapon, crossbow and clothing slots are shut and its Backpack lists only bags for its race). Works on both Vulkan and Metal (Metal untested).
- Load, Import & Save game dialog (`MeitouLoadDialog`, `MeitouImportModal`, `MeitouLoadModals`): 1440×810 floating rust plate rendered natively on `KitCanvas` in Meitou mode (`MyGuiScreenHost` omits `"load"`, `"import"`, and `"save"`). Multi-column sortable save table (checkboxes, Name + origin badge, Faction, Funds, Squad, Days, Location, Date) backed by an async metadata cache, real playthrough folder creation/renaming/navigation/move/deletion in Meitou's save directory, remembered `Hide Kenshi saves` filter, typed-number confirmation modal for multi-save and whole-folder deletion, right-side 16:9 screenshot preview card (`meitou-screenshot.png` on Meitou saves) with the selected save's details (Game time, Meitou version or, without one, File version, Saved, Squad size, Cats, Location, Mods: data mods without the base game's files plus `environment.json` code mods, each once, and Play time, "-" when the save has none; [save.md](formats/save.md#camera-type-56-id-1051-the-world-record)), merged `Import game...` modal (5 carry-over checkboxes with inline descriptions beside world/difficulty settings with expanded `Bandits loot the player` and `Easy prospecting` explanations), and Save mode (writable saves only, save name box on the preview card, direct saving into the active playthrough folder with overwrite confirmation). Works on both Vulkan and Metal (Metal untested).
- Loading screen (Meitou mode): bottom-left loading plate and bottom-right tip plate use the same nine-sliced dark rust plate (`MenuArt.WindowSurface`); the loading plate has a dark header band (`LOADING`, brass `%` readout, compact spinner), running step line, and a recessed 9px forged brass-bone progress bar with bevelled edges and a bright leading-edge cap.
- Floating windows that follow the HUD (message and confirmation boxes, the pause menu, dialogue, character import) take
  `HudComposer.WindowScale`: the HUD's base scale, less only where the viewport is too small for the window. No fixed upper limit: the base
  scale grows with the framebuffer's pixels, and a window capped at a number is undersized on a Retina or 4K screen and under a larger
  Interface scale (**Observed** 2026-12-14, 3840x2160 Retina framebuffer: the exit confirmation capped at 1.40 beside a title menu at 2.4).
- Settings window: 1120×720 units at scale min(height / 900, width / 1280) of the framebuffer's physical-pixel size (on a high-DPI
  display more than its points: Retina's twice), at least 0.35 and no upper limit, so it fills the same share of the screen at any resolution.
- Title, both modes: game data or level file problems of the load (missing mod, changed record type...) show bottom right as
  `N game data problems, see log.txt` (13, `InkDanger`); log.txt lists a count by kind and the first 20.
- In-game HUD docks (`HudComposer`), the same state as the Faithful panels:
  - Per-widget options: options relating to a specific HUD widget go next to that widget in HUD Edit Mode (`MeitouDockOption` chips in `HudComposer` / `HudEditOverlay`), not in Settings -> Interface (which only holds global HUD settings such as theme, layout preset, opacity and rust grain).
  - HUD Edit Mode opens from Settings -> Interface or the Edit HUD key (`InputAction.EditHud`, unbound by default), which pressed again saves the layout and leaves it (`HudComposer.ToggleEditMode`). Its control bar (Normal/Build, Snap, preset, Reset all, Cancel, Save) sits at the top and moves to the bottom when the pointer comes near, where it stays to be clicked; it goes back up only when a dragged or resized dock comes near it (`HudEditOverlay.PlaceControlBar`).
  - Inspector (`InspectorDock`): the lead character's panel, or while a building is selected its panel (`BuildingInspector`: the lines of
    `BuildingSelection.BuildingLines`; a labelled button line, such as Open to public or For sale, sits at the right of its row, a bare one
    (Dismantle, pause, doors, mod buttons) in the grid under the rows; a click runs `PlayerInterface.ExecuteUiAction`, the For sale button asks
    for confirmation, [house purchase](simulation.md#town-house-purchases)). **Observed** (headless run on a new game's save in Stack: a
    Small Shack for c.1,500, the confirmation, the purchase). Its stat rows show each stat's trained level and change to the effective value as
    the stats window does (`MeitouStatsWindow.ReadStat`, `HudStatLine.Stat`); with `Effective stat values` (`HudEffectiveStats`, default off,
    nested under Meitou UI in Settings -> Interface and on the Inspector in Edit HUD mode) they instead show the effective total coloured by its
    modifier, matching the Faithful panel and original Kenshi.
    Edit-mode options: `Rib cage` / `Clean bars`, `Bar colours: Paper` (default, the game's paper bar textures) / `Colour` (`HudBarColours`;
    in both bar styles, character rows only: a dark track with flat fills with a lighter top edge, `bar-colour-life` green for flesh and Blood,
    `bar-colour-robot` blue for robotic limbs, the Hunger row's middle layer, its hunger below the penalty line, `bar-colour-hunger` amber; the
    other layers their flat bar tokens, label ink picked against the green), `Katana`, `XP hairlines`, `Effective stats`. In both colours a stump or crushed limb
    draws `Kenshi_LifeBarCrushedSkin` (`Kenshi_UI.png` 338,117, its X pattern) over the whole bar on top of the fills, as the original's row
    (`MedicalBarLayers`). The header's name (15) and faction (12,
    muted) and a status that is not bad take the paper ink; a bad status `bad`. Its bars, the building panel's and the outpost card's meters
    ease toward a changed figure, but a character, building or outpost newly shown, or shown again after a gap, starts at its own figures, and
    a building row that changes meaning starts afresh (`KitMotion.SnapBars`, `KitMotion.ShownSubject`, #2346).
  - Command (`CommandDock`): its edit-mode option `Run speed: ...` (`runSpeedLabels`) cycles how the run speed control shows Walk, Jog, Run or Group: Icon and text (default), Icon only (the name where the atlas lacks the icon) or Text only; icons are `MeitouAtlas.RunSpeedIcons` (`Kenshi_CharacterSpeedSet`), while the classic bar keeps the game's icon (`OrdersPanel`, `SpeedPanel`).
    Besides the arrows, a left click on the `Floor N` readout steps the viewed floor up and a right click down (no lower than 0, as the down
    arrow); a left click on the run speed label steps the selection's mode forward, a right click back. Meitou's; the classic bar keeps the arrows only.
    The speed buttons carry no numbers, since the fast speeds are the player's to set: a small dark tag (`SpeedButtonTag`, e.g. `2x`) names a
    play-speed button's live speed above it while it is hovered, and above the newly chosen one whenever the speed changes (click, key or
    other) for 1.5 s, then fades out over 0.4 s; the pause button has none. It takes no input and is drawn after the dock's cached slice.
    Job queue: every row is drawn alike (the top one is not marked); a job the jobs switch turns off is muted. A grip of six dots at each row's
    left marks it draggable (`JobRowDrag`): a row held and moved 4 px lifts under the pointer (wider, lighter, brass rim, shadow), the others
    slide aside and renumber to open its landing slot (a recessed rim), and the dropped order holds until the snapshot shows the move. A job the character would take
    up but cannot run is stuck: a muted red row with a "no" sign (ring and diagonal) before its buttons, its cause on hover ("Unable to
    complete action: ..."). The cause is set where the job pass decides the job cannot run (`ProductionSystem.Runnable` / `Blocked` and their
    steps; kept by `DecisionSystem`'s full job walk) and published as `CharacterSnapshot.JobsStuck` (`JobStuck`, `JobStuckMarks`): building
    unfinished, out of job range, fully staffed, no working arm, no power, broken, empty craft or research queue, an input empty that the
    operator cannot fill, output full (without hauling: state 63's line; with it: no room to carry the item, or no storage takes it), a hauler's
    item its storage has no room for, bench leftovers nobody hauls, a followed character that left the world. A job with nothing to do (nothing
    to haul, no patient, a growing farm, a code mod's production hold), a passing state (getting up, a melee threat, a repertoire narrowed for a
    while, a followed character down) and a site not found (it may lie in an unloaded town) are not marked. Jobs below the one that runs are
    not asked, so not marked; a reordered list shows no marks until the next look. Meitou's (the original's job pass shows no text,
    [perma-jobs](game/ai-tasks.md#perma-jobs)); drawn with the shared UI primitives on both backends (Metal untested).
  - Squad (`SquadDock`): left in its default area (bottom-centre, not moved sideways or resized) it is centred on the free span between the
    inspector's and command dock's placed boxes that reach its bottom edge, 8 units from each, and takes no more columns than fit there; the
    two docks differ in width, so centring on the screen put large squads under the command dock (#2413). A moved or resized dock keeps its box.
  - Outpost card (`OutpostDock`): shows only while the camera pivot is in a town of the player's faction or one holding a building the
    player owns, as the original's town panel ([Town panel](game/ui-screens.md#town-panel)); a new game has none until a house is bought (**Observed**, the same run: the card appeared with the purchase).
  - Stats window (`MeitouStatsWindow`): 900×692 draggable floating plate rendered natively on `KitCanvas` while `FaithfulScreens.IsOpen("stats")` is true (`MyGuiScreenHost` omits it in Meitou mode), with a 160ms fade-and-glide open animation (100ms close fade). Draggable parchment header (character name + close), 4 top Attribute cards, 4 scrollable Skills column wells with 2px XP hairlines, effective modifier deltas (`+N`/`-N`), inline race XP bonuses (`+N%`/`-N%`, matched to delta size), and a two-pane bottom detail well (232 logical px tall: Next level bar + scrollable Stats Affected on the left; Training + wrapped Description on the right, scrolled together). Works on both Vulkan and Metal (Metal untested).
  - Overview window (`MeitouOverviewWindow`): 1160×704 draggable floating rust plate with worn-parchment header and tab bar rendered natively on `KitCanvas` while `FaithfulScreens.IsOpen("overview")` is true (`MyGuiScreenHost` omits `"overview"` in Meitou mode). Houses 7 tabs, 8 in a session of several players: interactive World Map (`OverviewMapTab`), Faction relations (a player faction's row opens its players and war and peace) + parchment Information ledger (`OverviewFactionTab`), full pan/zoom node-based DAG Research tech tree with tier columns, dependency lines, lineage hover highlight, queue and parchment dossier (`OverviewTechTreeTab`), Crafting (`OverviewCraftTab`), Squads (`OverviewSquadsTab`), parchment Dialogue log (`OverviewDialogueTab`), 2-column AI controls (`OverviewAiTab`), and the Clan tab's clan column and Leave faction picker (`OverviewClanTab`, `ClanSection`'s lines). Works on both Vulkan and Metal (Metal untested).
  - Inventory and container windows (`MeitouInventoryWindows`): native `KitCanvas` rendering of `inventory`, `bag`, `limbs`, `loot`, `trader`, `storage`, `bench`, and `building` (`*-own` / pinned) screens using the exact `FaithfulScreens` slot geometry and interaction model (preserving drag/drop, pinning, splitting, rotation, animal/mod slots, and tooltips) with rust plates, parchment headers/summary cards, recessed iron grids, and rotated item icons (`MeitouUiRenderer.RotatedTexture`). Works on both Vulkan and Metal (Metal untested).
  - Prospecting window (`MeitouProspectWindow`): 620×562 unified rust plate with folded parchment header, overview cards, clickable resource rows, and live prospecting heatmap rendered natively on `KitCanvas` while `FaithfulScreens.IsOpen("prospect")` is true. Works on both Vulkan and Metal (Metal untested).
  - Multiplayer window (`MeitouMultiplayerWindow`): the title's Multiplayer window drawn natively on `KitCanvas` while its screen is open (`MyGuiScreenHost` skips `"multiplayer"` in Meitou mode), from `MultiplayerDialog`'s state and actions, its boxes' texts kept in the dialog's screen so both UIs share them. 860×600 rust plate with the title dialogs' 220ms fade-and-glide open (130ms close), a Host / Join segmented switch whose page fades and slides in from its side (180ms), the games to host (New game with its start, then the saves, newest first) and the recent servers as selectable rows (double click hosts or joins), the start stepper, port, Co-op / Clans, connection and masked admin password fields, the player's name above the footer, and a status strip with a sweeping brass shimmer while the server starts. Implemented for both Vulkan and Metal (Metal untested).
  - Host menu (`MeitouHostMenuWindow`): the in-play host menu drawn natively while its screen is open (`"host"` skipped in Meitou mode), from `HostMenuWindow`'s state and actions; the save name box's text stays in the menu's screen. 900×560 rust plate with the same fade-and-glide open, the players as cards (name with `(host)`, faction, ping coloured good ≤100 ms / fair ≤200 ms / bad, a player who left greyed as `away`, a Kick button on each connected non-host, which asks first), Co-op / Clans with a line on what the chosen mode means, the server's saves as rows newest first (click fills the name box, double click asks to load), the name box with Save, Quick save and Load, and the server's last answer fading in at the foot. Esc closes; Enter only ends the name box's editing (a picked save's name fills it, so Enter saving would overwrite it). The native pause menu shows **Host menu** after Load game for the host. Implemented for both Vulkan and Metal (Metal untested).
  - Pause menu & banner (`MeitouPauseMenu`): Escape pause menu (`"menu"`) and gameplay `PAUSED` banner (movable, scalable, hideable `paused-banner` dock in HUD Edit Mode, defaulting to top-center) rendered natively on `KitCanvas` using weathered rust plates while keeping Kenshi's western stamp banner font (`MailartRubberstamp-Regular.ttf`). Works on both Vulkan and Metal (Metal untested).
  - Chat (`MeitouChatPanel`): the multiplayer chat is the `chat` dock (movable, scalable, resizable, hideable and with its own opacity, 20-100%, in HUD Edit Mode while the game plays on a server; default top-left). The plate grows from the box's anchored edge (down from its top when the dock is top-anchored, else up from its bottom) with its lines, capped by the box; a hidden chat still shows while typing ([replication](replication.md#chat)).
  - Dialogue, Message boxes, Context menu & remaining screens (`MeitouDialogueWindow`, `MeitouMessageBox`, `MeitouContextMenu`, `MeitouMyGuiScreens`, `MeitouControlPainter`): native `KitCanvas` / `MeitouUiRenderer` rendering for NPC conversations (`"dialogue"`, live NPC & player portraits, folded parchment speaker header, dark iron speech well, numbered forged reply cards), modal message/confirmation/stack-split/building-rename boxes (`"message"`), right-click radial/stacked context menus (`context-*`), left-edge tutorial hint pills, top-right feedback pill, the remaining MyGUI screens (`"tutorials"`, `"editor"`, `"file"`, `"feedback"`, `character-trade`, `"leveleditor"`, and F10 `"debug-characters"` / `"debug-items"` / `"debug-spawn"`), and all remaining `UiControl` overlays (hover tooltips, build resource readouts, knockout/lockpick chance popups, low-VRAM warning danger plate, world-space name tags/task bars/damage floaters/speech bubbles, drag ghosts, title/credits, Settings, Photo Mode, and Meitou loading screen panels) coalesced into one `MeitouUiRenderer` GPU pass per in-game frame. Shared UI textures, async icons, rendered icons, and pointers live in `UiTextureStore`, so `UiPainter` is created lazily only when switching to `UiMode.Faithful` and disposed when switching back to `UiMode.Meitou`. Works on both Vulkan and Metal (Metal untested).
  - Build menu (`MeitouBuildWindow`, `BuildGizmo`): rendered natively on `KitCanvas` while `BuildMode.Active` is true (`MyGuiScreenHost` omits `"build"` in Meitou mode), with a staggered cubic-eased vertical slide-and-fade transition between the regular HUD docks and the build bar (240ms in, 200ms out) plus a 140ms horizontal glide on the Building Details plate. Minimalist bottom-left selector plate (full-width live search with caret, drag/word selection, and clipboard shortcuts via `TextField`, scrollable Categories rail, 4-column building/furniture icon grid with variant count badges), compact Building Details plate immediately to its right (selected name, `< N / M >` variant stepper, material costs with borderless aspect-preserved item icons, estimated build time, scrollable description), and compact bottom-right Actions plate (`Floor N`, `Gizmo` toggle with 3-axis indicator, `Precision [SHIFT]` smooth-slowdown toggle, `1mm Grid` option toggle, parchment `Confirm`, forged `Undo` and `Close`, single-line controls hint, floating placement error banner). Supports `Ctrl+Z` undo and `Ctrl+Y` / `Ctrl+Shift+Z` redo across queued placements, deletions, and gizmo moves. Placement ghosts (`WorldObjectRenderer.MeitouGhosts`) render in normal material colours with a white highlight sheen and crisp green silhouette outline while actively placing (red when blocked), distinct from settled queued ghosts (dimmed normal colour + brass outline). Queued ghosts and already-placed player furniture can be selected in build mode to move with a sculpted 3D-projected X/Y/Z arrow translation gizmo with a brass rotation ring that turns the item about its vertical axis as the cursor sweeps round it (Precision slows movement to 0.2× without snapping; the `1mm Grid` option locks placement and gizmo movement to 0.01 world units = 1 mm and draws an adaptive hierarchical world grid overlay) or removed directly via a floating `×` button (`MoveBuilding` / `CancelSite` / `ConfirmDismantle`). A gizmo move goes at most half the item's size (its larger side across, its height up or down; 2 units at least) from where it stood when the build session first moved it (a queued ghost: where it was placed), the drag's pill showing `Max range` at the edge: the Gameplay page's *Limit building move distance* (on by default) turns it off, but not on a dedicated server, which keeps it on for every client unless started with `--free-building-moves` ([server rules](replication.md#server-rules)); the level editor never limits it. Implemented for both Vulkan and Metal (Metal untested). In the level editor's BUILDINGS tool the gizmo control splits into `Move` and `Rotate` (Pitch X, Yaw Y and Roll Z rings) and selects any placed player building or session-placed level building.
- Type: Exo 2 600. 24 window title, 22 primary label (upper, 0.08em), 20 headings, 16 body,
  14 menu items (upper, 0.1em) and stat rows, 12 captions, 10 key badges (upper).
- Focus 2px `brass-light` ring offset 2. Meitou-only keyboard focus (Tab, Shift+Tab over a window's buttons) draws it round the button in the Meitou UI mode, also on the original layouts' windows ([ui-input](game/ui-input.md#edit-boxes-and-keyboard-focus)); the Faithful mode shows none. Disabled `greyed-bright`, plate at 50%. Paper brightens 10%
  on hover and drops 1px on press. Settings/title hover brightening eases in/out over 160ms.

## Copy

Nouns for labels, verbs for buttons, title case in source (menu styles uppercase it). Numbers in
full (`64 / 80`), money `c.4,250`, true minus `−14`, details joined with ` | ` (never middots `·`), no percentages,
emoji or exclamation marks.

## Textures

Atlas `data/gui/gfx/Kenshi_UI.png`; rectangles from `data/gui/skins/kenshi_skins.xml`
(**Verified**: read from the XML). The script lists every crop; notable:
GenericTextBoxSkin 341,446,186,102; Button1Skin 612,766 (pushed 741,766) 118×45; MessageSkin
761,251,170,70; rust 1342,120,492,546; menu icons from the order sprite 0,0,256,170.
**Observed** (visual inspection of the cropped `reference/textures/rust.png`): rust includes a
T-shaped metal joint. Settings use its uninterrupted right sheet (atlas 1620,136,200,510),
baked as a continuous window surface rather than stretching the joint across the dialog.
**Observed** (read installed `kenshi_skins.xml`): `Kenshi_CloseButtonSkin` is 31×32;
normal/highlighted/pushed atlas crops start at (697/733/769,542). Settings reuse this skin.
**Observed** (installed `kenshi_skins.xml`): `Kenshi_Button1Skin` normal/highlighted use
the same raised atlas pieces; pushed selects the separate sunken pieces at x741.
**Observed** (installed `kenshi_images.xml`): the order sprite's named pointer images include
arrows, talk, light, lock/lockpick, door/escape, house, tools, mining, lifting, pickup, medical,
hand, search, use/gears, steal, knockout, scavenge and invalid. They are action cursors, not
dedicated save/load icons. `Kenshi_SaveGamePanel.layout` uses a plain captioned Save button;
no dedicated save image was found in these resources or by inspecting the atlas.
