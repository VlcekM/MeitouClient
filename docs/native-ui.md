# Native UI and extensions

UI mode (--ui/Tab) is independent of graphics. Both modes use the installed MyGUI layouts,
skins and fonts for the in-game HUD, windows and Escape menu. Meitou customises the title,
scene transitions and settings; Faithful retains their original presentation where implemented.
Vulkan paints both, choice persisted. `Meitou.Game.Ui` uses no window, GPU or simulation types.
Host supplies snapshot text/availability and actions that enqueue commands. Extensions receive
read-only binding copies, never mutable world. [MyGUI](formats/mygui.md), [parity](faithful-ui-parity.md).

## Settings

`SettingsMenu` shares category/row geometry and input between both modes: Display, Graphics, Interface, Controls, Advanced, Audio, Gameplay,
Fixes, Mods. Faithful uses MyGUI skins; Meitou the [UI kit](meitou-ui.md)'s rust plates and paper Save. Tab or Options opens it;
Esc/X/Save saves and returns. Changes apply live (the active upscaler shown beside the requested one); texture quality needs a
restart. Display and Graphics rows come from the launcher's catalogue (`LauncherSchema.Find` / `Order`: name, range, direction,
value text, choices, impact, order), so the game and the [launcher](launcher.md#graphics) show them alike; the Tab panel slider
only reads and writes the value.

Controls opens on the keyboard and mouse Overview, followed by Key bindings. ANSI, ISO and JIS previews use `keyboardLayout` in `meitou.user.json`;
Auto estimates the shape from the system region and active key labels, not hardware detection. GLFW supplies printable labels without changing binding IDs.
Unsupported keys are disabled. Selecting a key or modifier combination shows registered game/mod actions, contexts and conflicts (not arbitrary mod callbacks).
The overview search matches action, key and owner names across all registered controls, including unbound actions, with matches on the selected key first.
The category filter narrows the same results without hiding the keyboard. Edit and Assign a control reuse the binding editor's reserved-key and conflict checks,
preserving other bindings; Share on an occupied key keeps its existing assignments and shows conflicts as warnings. Delete/Backspace removes a binding; Esc cancels.
A modifier key on its own goes only to the action that has it by default (`SettingsMenu.LoneModifierAction`): Alt to Highlight, left Ctrl to Orbit.
The assignment and sharing drop-downs have their own search field; long drop-downs share the settings scrollbar.
**Observed** at 1600 × 900: Space lists both contexts, and direct rebinding preserves other bindings and persists.
Metal runtime untested.

Search (`SettingsSearch`, the header box; a click or Ctrl+F focuses it): every row of every page (including Mods) whose name or hint holds each
typed word (as written or translated) is listed under its page's name (Graphics > tab), with its live control and a mode's custom value. The
results are two groups that fold, Meitou and Mods, each header with the number of rows found; a page's and a mod's rows fold too, and
Collapse all / Expand all act on both levels. All start open and keep their state until the game closes. A row its effect hides is not found. The box (`TextField`) selects with Shift and the arrows / Home /
End and Ctrl+A, and cuts, copies and pastes with Ctrl+X / C / V; focusing it selects its text. Esc in the box empties it, then leaves it; outside it, Esc ends the search before
closing; a page button ends it too.

Mods (`ModsPage`): the mods of the load order with each `.mod` header and its game data problems (`ModReport`; as on the title, a record defined again or changed before any file defines it is only
logged: `GameDataIssue.IsProblem`), a Copy
button for the selected mod and one for all problems; a summary line under the version text opens it. Separator files (`[1]---[...]---.mod`) are listed without detail.
Under a mod's row, a Settings group holds the settings its code registered (`ModSettingsRows`, [modding](modding.md), "Settings"),
open the first time it is shown, its rows the page's own switches, sliders and lists; a changed row is brass with a Reset link. A setting's
`SubGroup` folds it under a sub-group header (its own arrow, open the first time), and a setting its `VisibleWhen` hides is not drawn. A group
whose mod mods.cfg does not list comes after the list under the mod's name. A setting with a `Tab` is also a row of that Graphics tab, after
the tab's own rows, the mod's name on a plate beside it ([modding](modding.md), "Graphics tabs"). While a mod has settings, Collapse all and Expand all (arrows to and
from a line) sit at the title's right end; Display and each Graphics tab with features to fold have them too.

Graphics techniques that exclude each other are one list each on the Lighting tab (`WorldFrame.AddChoiceSliders`), heading their feature group:
Sun shadows (Off / Faithful cascades / Meitou cascades / Traced: Off is the shadow distance at its left end; Traced and the
global illumination are independent), Ambient occlusion (Off / SSAO / GTAO), Global illumination (Off / Probes /
Probes + hybrid). Each reads and writes the switches it stands for, which keep their saved keys and get no rows of
their own; the screen-space contact shadows, in the Shadows group, have no row where the device traces rays. The looks and the tiers set the switches, not the choices.

A row whose setting is read at start-up only (`SettingsMenu.RestartKeys`: graphics card, texture quality, the water grid and its wave resolution) carries a tag beside its name: "Needs restart", and a filled "Restart to apply" once its value is no longer the one the game started with. The Display page folds the upscaler's and the HDR output's settings under their rows, as the Graphics features, and the Advanced page folds a slider per skill under Squad XP. An optional effect's switch is Off | On.

Overridden by host (`HostRuledRows`): while the game plays on a server (a joined one, or the server its own Host page started), the rows that set
the world show the server's settings ([world settings](replication.md#world-settings)). The host and the admins change them as in a game of their own
and the server applies each at once. For everyone else they are greyed and tagged "Overridden by host", and a page's all switch leaves them alone.
Restore defaults resets the server's for its host only. A mod's [server-wide settings](modding.md#registration-surface) are shown alike. They are
the Gameplay page's rows, the simulation's fixes and changes on Fixes and Advanced, the offscreen world, the body rates, Loot into backpack, Item
rotation, Dropped items kept and luckyren Mode. The faction limits and Dye all colourable player gear, which a server is given when it starts, show
the server's value greyed for the host too, tagged "Set when hosting starts". A dedicated server's building move limit carries the same tags, shown
on, and the camera leash (forced unless the server frees it or the player is an admin, as the host is; `ClientSession.LeashForced`) the first one.

Options relating to a specific Meitou HUD widget (such as `CommandDock`'s `runSpeedLabels`, `InspectorDock`'s bar style/decorations, or `SquadDock`'s layout/edges) go next to that widget in HUD Edit Mode (`MeitouDockOption`, [meitou-ui](meitou-ui.md)), not in Settings -> Interface.

Graphics (`LookPresets`, `QualityTiers`, `FeatureGrouping`; `--settings-showcase` with `--screenshot` captures it) has two
rows above its tabs:
- **Look**: a segmented **Faithful | Meitou** toggle (`faithfulLook`) beside a per-mode **Preset** drop-down (`lookPreset`: `Default` for that
  side's built-in look, plus the player's and enabled mods' presets belonging to that side; [modding](modding.md), "Look presets", marked with the
  mod's name, not saved over or deleted) and a **Manage** toggle for preset actions (`Revert`, `Save` / `Delete`, `Save as`, `Share`, `Paste`).
  Faithful shows and allows only base-game Kenshi settings and Faithful presets (hiding Meitou-only effects, sliders, techniques and Colour / Post FX /
  Interface tabs, keeping base-game sliders uncapped with Faithful range markers); Meitou shows all settings, effects and Meitou presets. Switching
  between Faithful and Meitou restores each side's last chosen or saved preset. Faithful turns every Faithful / Meitou effect switch off and sets look
  sliders to the game's value (the one the label names, "(0 = game)"), keeping strengths under switches and leaving pure-performance switches alone
  (Mesh welding, Far impostors, Foliage levels, Character levels: `PerformanceSwitches`), which save memory or time without changing the picture.
  The look is every setting with a look role (`LookRoles`) and those no tier sets that it holds instead (`QualityTiers.HeldByLook`: taste and content,
  Draw distances and Foliage ranges, the no-cost blood, wave and GI knobs).
  Modified look settings show `{1} modified` and brass dots on their Graphics tabs (plain Faithful leaves mods' look settings alone). Save as saves
  the look on the active side as a preset of that side. Files
  `presets/<name>.json` beside `meitou.user.json` (`format`, `name`, `meitou` = the build's tag, `look`: `faithful` for a Faithful
  preset, `values`): a preset holds what differs from Meitou's and, a Faithful one, from the game's, so an older game reads it as the
  nearest Meitou preset; a Faithful one also holds the technique choices above Faithful's caps, set with it (the others capped). Share copies the look as it is now
  (`MT1:` + base64 of the deflated JSON), Paste adds one with its side (at most 64 KiB inflated; names at most 40 characters,
  `LookPresetFile`, shared with the launcher). A preset whose file fails to write is not added. Unsaved `faithfulLook` is guessed from
  the effect switches (tier switches and bloom ignored) and not saved; `--faithful all` / `--meitou all` set it, a partial list leaves it
  guessed. With a saved Faithful look an effect switch that has no saved value (one added since) starts Faithful (`LookPresets.StartFaithful`).
- **Quality**: Potato / Low / Medium / High / Ultra / Extreme / Custom, always the tier the settings sit at (`CurrentPreset`; a moved slider
  makes it Custom). Each tier is meant for a class of GPU: Potato an Intel integrated one or a card under 3 GB, Low a GTX 1050 Ti to an RTX 3050, Medium an RTX 3060, High an RTX 3070 to
  4070, Ultra an RTX 4070 Ti to 4080, Extreme above. It sets the distance, foliage, grass, reflection, shadow, particle density,
  filtering, texture, terrain material distance, ground relief quality and depth (20 cm), reflection samples, shadow cascade count,
  shaft and ambient occlusion quality sliders, and with the Meitou look its switches (`PresetToggles`):

  | Switch | Potato | Low | Medium | High | Ultra | Extreme |
  |---|---|---|---|---|---|---|
  | Advanced materials, ground trails, water contact foam, far grass cover | off | off | on | on | on | on |
  | Blood on surfaces, water beads, rain drops and puddles (their cost shows in their content: 2.5, 0.6 and 0.6-0.7 ms, **Observed** on a Radeon 8060S at 1080p, High, with fresh blood and in forced rain) | off | off | off | on | on | on |
  | Contact shadows (0.4-0.8 ms there; with the traced sun they do not run) | off | off | off | off | on | on |
  | Moving shadows ([render-shadows](render-shadows.md#movers); with the traced sun they do not run) | off | off | on | on | on | on |
  | Reflections, GTAO (quality Medium; High from Ultra, on Metal from Extreme: `PresetSlider.MetalUltra`, its full size cost an M6 2.4 ms for a picture as close to Medium's as two frames of High are) | off | off | off | on | on | on |
  | Rock smoothing | off | off | off | start default | on | on |
  | Simple terrain shading ([render-terrain](render-terrain.md#simple-material); set with the Faithful look too, `PresetToggle.Faithful`) | on | off | off | off | off | off |
  | Simple shadow filter ([render-shadows](render-shadows.md#simple-filter); with the Faithful look too) | off | on | off | off | off | off |
  | Indirect light, Indoor GI (off on a device without the GI: no ray queries or `--no-gi`, `GiSwitches`) | off | off | off | off | on | on |
  | Hybrid GI, traced sun shadows, lamp shadows, GI traced on characters (off without the indirect light's traced scene, `TracedSwitches`) | off | off | off | off | on | on |
  | Traced grass shadows | off | off | off | off | off | on |
  | GI radiance cache, GI 64 probe rays (Metal only, `PresetToggle.MetalOnly`: Vulkan's tiers leave them as they are) | off | off | off | start default | off | on |

  The sliders that are not multiples of the start default (`PresetSliders`, fixed values; High is pinned):

  | Slider | Potato | Low | Medium | High | Ultra | Extreme |
  |---|---|---|---|---|---|---|
  | Terrain material distance | 10000 | 15000 | 20000 | 30000 (the game's) | 45000 | 45000 |
  | Shadow cascades | N/A | the game's 4 | 4 | 5 | 5 | 6 |
  | Light shafts quality | N/A | N/A | Medium | High | High | Ultra |
  | Ground relief quality | Low | Low | Medium | Medium | High | High |
  | Ambient occlusion quality (GTAO and SSAO) | N/A | N/A | Medium | Medium | High | High |
  | Reflection samples | N/A | Off | 2x | 4x | 4x | 4x |

  N/A: Potato and Low draw no shafts or ambient occlusion, Potato no shadows or reflection either. The tier still stores a value for each,
  used if the player turns the feature on (`keepAtLow`, the shadow distance or the reflection level).
  Medium's ambient occlusion is the SSAO (its GTAO is off), at the twelve taps it always had. Terrain material distance is a quality row, not part of a look: a look preset file that sets it no longer
  applies it.

  Extreme has Ultra's distances: it adds effects and quality, not range. The optional effects (depth of field, bloom, metal on buildings)
  are the player's at every tier. Lamp shadows are a tier switch (0.9 to 6.3 ms on an RTX 4090
  at 1440p, a lit hall at night the most), and so is the GI traced on characters (2.7 to 3.6 ms; High keeps GTAO without it); the lamps
  among traced grass come with the traced grass shadows. The far cascades past the traced sun are off at every tier. High sets render scale Quality 0.67
  (`UpscaleOptions.DefaultScale`; 1 without TAA, FSR or DLSS), not counted when reading the tier; Medium, Ultra and Extreme leave
  the scale; distances that follow a switch's side (Draw distances, Shadows) are multiples of that side's mark, so a tier reads
  the same in either look, and flipping such a switch at a tier takes its distances to that tier on the new side (`QualityTiers.KeepTier`). The ground parallax is on from High ([cost](render-terrain.md#ground-relief)). **Low** is to look like
  the original on a weak card: the whole ground material at the game's default texture quality, the game's sun shadows (its cascades at half their
  distance, 1024², the simple filter), the landscape in the water, FXAA at full size, half-size particles. **Potato** is what `--low-end` sets (`WorldOptions.LowEnd*`): the simple
  ground, no shadows, reflection or anti-aliasing, 0.75 render scale, the shortest distances, quarter-size particles; and, not with `--low-end`,
  the character draw distance at 2500, which play feels: fewer characters are drawn and stepped every tick
  ([simulation](simulation.md#far-cadence)). A Low saved before Potato existed becomes Potato (config layout 14). The effects that cost under 0.03 ms at Low (clouds and their shadows, planetshine, skin: **Observed**, an M6, Metal,
  1080p, each switched in one run) stay on at both. What only these two set (`LowTierSliders`: anti-aliasing, render scale, particle size, character distance) goes back
  to what it was on leaving them. Both hold the costly look switches off (AO, light shafts, water, Meitou shadows,
  displacement) without changing the preset; turning one on keeps it on at both (`keepAtLow`), leaving them gives them back (displacement,
  a quality switch outside the look, as they turned them off: `QualityTiers.ApplyLowOffOutsideLook`). The
  tier's name is saved (`graphicsPreset`); a saved name the settings do not sit at (one the launcher chose, or a tier whose
  switches changed with the build) is applied at start, and `High` is applied when neither a preset nor any graphics setting
  is saved yet (a fresh or reset config, matching the launcher's default). The menu, the launcher's preset row and the launcher benchmark apply the same tables,
  so a tier is one set of values everywhere; the benchmark only adds its own controls (window, anti-aliasing, no ray queries below Ultra).
  What no tier sets is listed with why in `QualityTiers.OutsideTiers` (the anti-aliasing method and its options: DLSS preset, FSR version, SMAA quality, sharpness; the player's by hardware
  and taste; settings that follow the hardware; taste and content; the distances' Faithful / Meitou base; savings on at
  every tier; no-cost blood and GI/water knobs); sky, lighting and surface art settings belong to the look (`LookPresets.LookRoles`: Light, Sky, Colour, Water, Skin, Surfaces), and every other graphics setting is a tier row or the look's (`LauncherSchemaTests`). The game logs the result at start:
  `settings  preset <tier the settings sit at> (saved <name>); <technique choices>; <anti-aliasing, render scale>; GI on the device: yes|no`.

Effects with a strength are a switch plus a slider that keeps its value while off (haze, heat haze, tone map and grade, night
grading, bloom). Bloom and the camera effects are optional (`Toggle.Optional`): off in both looks, Off | On, a preset may turn them on. Settings layout 2
(`UserConfig.Migrate`) drops layout 1's strengths saved at the game's value with their switch off, and a tone map of 0 (the
clamp is now the switch's off side); layout 4 turns the fifth-cascade switch into the cascade count (on 5, off 4). **Open:** presets and saved values are keyed by labels; renaming one loses them (no stable ids).

Tabs by subject, on two rows: Lighting, Water & reflections, Terrain, Vegetation, Objects, Characters, Sky & weather, Colour,
Post FX, Interface (`GraphicsSection`); a feature's distances are on its own tab. Lighting starts with the Shadows feature: the
sun's master switch heads it, the lamps' and the contact shadows are inside. Each lists features in `FeatureGroups`
order (`GroupRank`, the launcher's too): a row headed by its master switch or a title, its settings folded under it until opened,
whether the look or the tier sets them (`Role`). A master switch is Faithful | Meitou for an effect of the Meitou look, Off | On
for an optional one (`Toggle.Optional`), Off | Faithful | Meitou for the sun's shadows. An effect with several techniques keeps
them in one saved choice (`WorldFrame.ChoiceSliders`), which the menu shows as the master switch and a Technique row under it
(`SettingsMenu.Techniques`: soft cascades or ray traced; SSAO or GTAO; probes or probes and cache); turning the effect back on
returns to the technique last used. A row shows only while it acts (`RowShown`): an effect's settings while the effect is on, a
technique's with that technique (map size, filter and cascade count with the cascades; grass shadows with the traced sun; contact
shadows with the cascades; the cache's parts with the hybrid GI; GTAO quality with GTAO; the GI traced on characters with the indirect light). The launcher shows the choices as
drop-downs and hides by `ShownWhen`. A look row that differs from the preset has a brass name and Reset (a header for anything
inside); a moved quality row shows as Custom. Named values are drop-downs (two of them too, as the wave resolution's 128 and 256; only Off / On
is a switch), amounts sliders with right = more (terrain error mirrored, `Slider.Reversed`). The Meitou water's own rows (grid segments, wave
resolution, wave scale, the clarity rows) show only while the water is Meitou, in the launcher too (`ShownWhen`).
The `aa` and `particles` switches are hidden and not read back (`HiddenSwitch`): drop-downs cover them. Interior lamps is on
Advanced (stealth counts its light), and so is Lamp warmth (no look preset sets either). Each Graphics row names its **impact** (No, Low, Medium, High, or Faster with Meitou;
`ImpactOf`). **Observed** 2026-11-17 (RTX 4090, 1440p, render scale 1, pass meter GPU total, each setting one notch down against a baseline
re-measured every 12 settings): a hall full of characters at night, a city at night, a town by day, a close-up on sand, and the town's wide
view for the distances. High saves 1 ms or more in one view (indirect light 2.8 to 11.4, render scale 0.67 3.3 to 8.5, lamp shadows 1.1 to
4.6, GI traced on characters 2.7 to 3.6, indoor GI 2.3 in the hall, sun shadows 1.7 to 1.9, planetshine 1.4 at night, reflections 0.65 to
1.4, anti-aliasing 1.2 to 1.4, ground parallax 1.4 on a close-up, hybrid GI and the radiance cache 1.2 to 1.3 in the city, traced grass
1.15, water reflection 1.0); Medium 0.3 ms or more (AO itself 0.7 to 0.8, clouds 0.3 to 0.6, blood, metal, skin and eye effects 0.3 to 0.4);
Low less. The distances and densities save under 0.3 ms even in the wide view (foliage 0.47 ms in all there): they cost memory and streaming.
Noise is about 0.3 ms either way; a scene's baseline that jumps (a stall) is dropped. Advanced and Fixes start
with an all-Faithful / all-Meitou switch over their page's switches and two-mark sliders (luckyren Mode, Follow camera offset, Item rotation and Hide hats left out: optional, off by default).
The modal pauses simulation and captures world input; wheel/PageUp/PageDown scroll, Tab/arrows
focus/adjust, Enter activates. Highlight accepts a standalone Alt on release so Alt chords still bind.
Binding capture rejects conflicting/reserved controls; Esc cancels,
Delete unbinds. Defaults and cache deletion ask first. The viewer retains its debug panel.
Settings use 42px rows with a concise description for every setting, 14px labels,
13px values/buttons and 11px hints, with a 17px label-to-description offset;
paper section headers break up the dark plate. `FontPixels` specifies em pixels,
with 2×2 oversampling, kerning and fractional glyph positioning for small text and motion.
Wheel/PageUp/PageDown scrolling eases toward a clamped target independently of frame rate;
clicking stops the glide. Opening/closing takes 140/100ms, page changes 120ms, hover
brightening eases in/out over 160ms and dropdowns fade over 100ms. Hover keeps the raised
button artwork. Pressed buttons, toggled HUD buttons and selected settings use the sunken skin.
A group (a feature’s header or a row with settings under it, and those settings) is one box with a faint warm tint inside
one rim (`main` at 30%), a hairline under the header; a standalone setting is a darker card with a fainter rim.
Motion changes opacity/position, keeping type size fixed and input aligned.
Interface > Show mod information (`UserConfig.ShowModInformation`, on by default) shows the mods line at the bottom of an item tooltip and a building description ([ui-screens](game/ui-screens.md#tooltips)).
Interface > Item comparison (`UserConfig.ItemComparison`, off by default) shows the matching worn item beside an unequipped item's tooltip (hovered left, equipped right, whichever side of the window the pair takes); holding Shift also shows it while off. Interface > Comparison deltas (`UserConfig.ItemComparisonDeltas`, on by default) adds the difference on shared number rows ([ui-screens](game/ui-screens.md#tooltips)).
Interface > No animations (`UserConfig.NoAnimations`) makes every Meitou UI transition land at once: opens and closes, slides,
fades, hover glows, bars and damage trails, scroll easing (`KitMotion.Instant`, the settings window's `MenuMotion`, the title hovers);
pulses hold steady, text cursors still blink. The original's own fades (biome banner, squad tab alerts, combo lists, move marker) stay.
Window art is a continuous surface baked at 2x the logical size;
only buttons use nine-slice scaling. The dialog is 1120×720 logical pixels; no yellow focus rings/underlines.
Weather/time previews are omitted.
Advanced contains cache actions.
Pages omit descriptive blurbs; field hints explain the setting's effect and useful constraints.
The sidebar shows the build's nearest Git tag and short commit (`BuildVersion`): the tag is embedded during compilation, the commit is
read from `MeitouClient.revision` beside the assembly, so a new commit recompiles nothing. `BuildGitTag`/`BuildGitCommit` override them and
embed both (the release scripts, source archives).
Click a slider's number to type a value (selected initially); Enter/Tab or clicking outside
applies it, Esc cancels. Decimals (dot/comma), scientific notation, numpad, Ctrl+A and cursor/
selection editing are supported. Invalid/non-finite input leaves the setting unchanged;
valid input is clamped to the slider range and uses its existing rounding rules.

## Extension API

Provisional ApiVersion1: IUiExtension registered explicitly with UiHost.Register, returning
IDisposable. No automatic mod-DLL scanning/loading; incompatible versions/duplicate module IDs
or keys rejected. Keys namespace extension-id:local-name. Failed registration rolls back;
disposal removes factories/styles/overrides/actions/contributions/map marker and line sources/menu row sources/squad AI
options; re-register supported.

RegisterControl builds UiNodes; RegisterStyle supplies state colours/alignment/skin/font/scale/
TextPadding UiInsets; OverrideStyle scoped replacement. RegisterAction receives read-only frame
context/string argument; disabled controls never call it. Contribute supplies ordered slot tree
with optional UI-mode restriction. OverrideControl can extend context.CreateBaseControl(id).
AddMapMarkers adds world map markers from a per-frame source (modding.md "Map markers"), AddMapLines lines ("Map lines").
AddSquadAiOptions adds tick buttons to the overview's AI tab, AddBuildingActions button lines to the
selected building's panel after the game's own, AddBuildingRows bars under its Condition, AddTownPanelLines lines (text or buttons) to the
town panel under the game's own, AddCharacterPanelLines lines under the HUD's stats lines,
AddJobPanelButtons buttons above the jobs list; a click queues SimCommands
([modding](modding.md#registration-surface)).
Source/test interfaces are authoritative for signatures; samples in Ui extension tests.

Builtin `meitou` actions drive the original controls in both modes. UiSlots:
hud.toolbar,hud.selection,hud.squad,hud.overlay; first3 map original regions in both modes,
overlay viewport. Equal-order later contribution draws above earlier; shared slot does not automatically
insert into builtin layout. Override factory or choose explicit child placement.

## Layout, input and lifetime

Panels/labels/buttons/images/text boxes/scroll views, per-node looks and pointer events
([modding](modding.md#registration-surface))/compound children: pixel/percentage/offset/right-bottom placement,
absolute/row/column flow, padding/gaps. Parent disabled propagates; clip drawing/hits to parent/
slot. Labels and images pass input through; panels block world in region. An image node
(`UiNodeKind.Image`) shows the file at `UiNode.Image` (full path; PNG, TGA, JPEG, BMP, DDS) stretched
over its placement, cut off by the parent's clip; the painter reads it on a worker at the first
draw (`UiPainter.IconReady`) and shows nothing until then, or for a file it cannot read. With
`UiNode.Portrait` (a CHARACTER or ANIMAL_CHARACTER string id) it shows that record's portrait instead
([atlas cells](character-renderer.md)): square, transparent round the character, in the record's gear,
the same face every time; at most 32 records at once, the ones past that show nothing. F7 suppresses all UI mouse regions.
Registration/build/action on UI thread; fresh tree each UiFrameContext, no blocking callbacks.
Painter only receives UiControls, never calls module code. Contribution/action exceptions raise
UiHost.Diagnostic; failed contribution omitted atomically, others continue. Modules own resources
outside registration. HUD uses actual snapshot aggregates, shared portrait rendering and original
screen input in both modes, including I/C/M/T/Y shortcuts, map pan/zoom/orders and modal pause.
Inventory/stat interactions and current gaps are tracked in parity ledger.
**Observed** in `PlayerInterface.CreateUiPainter`: the HUD uploads the mod-resolved `Kenshi_UI.png` during setup.
The player's MyGUI sprites and Faithful skins borrow that texture. Their opacity mask uses the same decoded pixels.
The painter collects vertices into one upload/rendering and merges adjacent batches with matching
texture, sampling mode and scissor, retaining painter order. A scissor becomes the full viewport only
when all batch vertices lie inside it. Full GPU barriers/shared state occur at pass boundaries.
Font paths are cached; text geometry is keyed by caption/position/scale/colour and capped
per font at 512 entries/1 MiB, and dropped when the font's glyph atlas grows or restarts (its
generation). Fonts are FreeType glyph caches ([fonts](formats/mygui.md)); a text batch records
its atlas texture per run, so an atlas replaced mid-batch still draws correctly. Shape vertices are written in blocks. Opaque union area is reused
until its rectangle sequence changes. Standalone debug-overlay flushes still own their pass.
Inventory drags draw the cell's icon/count at its footprint size and original grab point,
above windows without intercepting drops; the source hides until release/cancellation.
Escape/right click cancels; changing the source snapshot or closing its window cancels too.
[Host](engine.md), [saves](simulation.md#quicksave-and-quickload).

## Text of a layout

A caption or hint written in a MyGUI layout is a source string of the player's language, not final text: the original looks it up in the
language's catalog (`locale/<code>/LC_MESSAGES/main.mo`) and draws the translation, the layout's own text when there is none. The layouts
caption sections in capitals (`SKILLS`, `WEAPON I`, `OPEN BAG`) while the catalog keys are written normally (`Skills`, `Weapon I`,
`Open bag`), so the lookup is made ignoring case as well as exactly (`Loc.TrCaption`, `GettextCatalog.FindIgnoringCase`; the case-free
index keeps the first spelling when the catalog holds both `Map` and `MAP`).

Punctuation that belongs to the panel stays outside the lookup: the dashes of the skill column titles (`"-" + Loc.Tr("Weapons") + "-"`),
the brackets of the jobs hint (`"[" + Loc.Tr("No jobs assigned") + "]"`) and the dash of the burden row (`"-" + Loc.Tr("Weightless")`)
are added after the translation, so a translation only ever holds the words. **Verified** (shipped `main.mo` of de/es/fr/ja/ko/pt_BR,
`GettextCatalogTests`): the catalogs have `Skills`, `Weapon I`, `Weapons`, `No jobs assigned`, `Weightless` but not the capitalised or
punctuated forms, and hold both `Map` and `MAP`. **Observed**: those captions render translated in the original, hence the case-free
lookup; the original's lookup code is not located.
