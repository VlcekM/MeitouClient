# Meitou UI Modding

Reference for extending the native GPU Meitou HUD (`UiMode.Meitou`) without MyGUI XML. Available from `ModApi.Version = 7` via `ModContext.MeitouUi` (C#) and `meitou.ui` (KenshiLua).

## Design Tokens & Themes (`ui-theme.json`)

Built-in theme: `meitou` (`Meitou Rust`).

Any data mod may drop `ui-theme.json` in its root folder (or register a theme via `context.MeitouUi.AddTheme` / `AddThemeJson`):

```json
{
  "id": "sand-brass",
  "name": "Sand & Brass",
  "rustOpacity": 0.55,
  "plateOpacity": 0.95,
  "colors": {
    "plate": "#1c1714",
    "plateRim": "#c4ae8c30",
    "paper": "#7a6d61",
    "paperLight": "#d9ceb8",
    "main": "#afa68b",
    "secondary": "#140806"
  },
  "radii": { "bar": 2, "portrait": 4, "button": 4, "card": 6, "window": 8 }
}
```

Other `colors` keys: `plateTintTop`, `plateTintBottom`, `plateRimSoft`, `wellFill`, `wellBorder`, `title`, `bad`, `badBright`, `good`, `brass`,
`brassLight`, and the inspector's Colour bars `barColourLife` (flesh, Blood), `barColourRobot` (robotic limbs, Oil) and `barColourHunger`
(Hunger below the penalty line).

Legacy theme keys `selectedFill`, `selectedRim` and `selectedInk` still load for mods. Built-in buttons use the pressed skin.

## HUD Seams & Anchors

Registrations made in `Initialize` reach the native HUD on both loops, whichever comes first (the Vulkan loop connects the mods before it
creates the HUD, Metal after), and each HUD made later gets them again (`PlayerInterface.ConnectModHud`). **Observed** (Vulkan,
`--headless --ui meitou --new-game`, a code mod with one `AddUtilityPill`): the pill shows above the Command Dock.

- `AddHudDock(id, MeitouDockOptions, draw)`: registers a floating HUD card (`<modId>:<id>`), automatically enrolled in HUD Edit Mode (movable with 4-corner/edge snap, scalable `75%..150%`, show/hide, optional `Resizable = true` with `MinWidth`/`MaxWidth`/`MinHeight`/`MaxHeight`, persisted in `meitou.user.json` and `MH1:` share codes).
  `draw` may take the dock's rectangle as a third argument (`(ctx, ui, rect)`): it is clipped to it and must draw relative to it.
  - `Bare = () => true`: no plate, and only the interactive widgets drawn in the dock take the pointer; elsewhere in it clicks, drags and the wheel
    go to the world. Asked every frame, so an edit option can switch it.
  - `Measure = ctx => size`: asked every frame for the size in logical units, in place of `Width`, `Height` and `Resizable`. The dock keeps its
    anchor and grows away from it. Null (or a size not above 0) means nothing to show: nothing is drawn and no pointer taken. HUD Edit Mode then
    shows a placeholder of `Width` x `Height` (or the size `Placeholder` answers, for a dock whose shape an option changes) with the title, so the
    player can place, scale and hide the dock at any time.
  - A throw in `draw` or one of these callbacks is logged and turns the dock off.
- `Active`: whether the Meitou UI is the interface style in use now. `IsHudDockShown(id)`: whether this mod's dock is part of the HUD now: `Active`,
  not hidden by the player and not turned off by a fault; true also while `Measure` has nothing to show or a menu or build mode covers the HUD.
  Both follow a change of style while playing, and are false before the interface is made, without one and off the host's thread.
- `AddHudDockOption(dockId, MeitouDockOption)` (or `MeitouDockOptions.EditOptions`): attaches modular toggle or cycling controls with hover tooltips directly near the dock in HUD Edit Mode (`MeitouDockOption.Toggle(...)`, `MeitouDockOption.Cycle(...)`). Works on both mod-registered docks and built-in dock IDs (`left-inspector`, `squad`, `right-command`, `outpost`, `banners`, `paused-banner`, `chat`).
- `AddInspectorDrawer(id, caption, draw)` / `AddInspectorSection(target, order, draw)`: adds drawers or inline sections to Character or Building inspector modes.
- `AddUtilityPill(id, order, draw)`: adds compact pills above the Command Dock utility strip. The strip lies outside the dock's hit area, so
  each interactive widget a pill draws (`Button`, `StanceToggle`, `Tick`, ...) registers its own rectangle: presses on it reach it, and the
  rest of the strip stays open to the world.
- `AddNavButton(id, label, isActive, onClick, tooltip)`, `AddStanceToggle(...)`, `AddFieldAction(...)`: a button in a column of the Command Dock:
  below WIKI, below the stances, and in a row of its own under RESCUE, MEDIC and PROSPECT. The column's own buttons make room for up to two
  rows (the row of field actions, three across, comes off the job queue); more scroll there with the wheel. A long label is shortened. A
  callback that throws turns its button off with a line in the log.
- `AddOverviewTabButton(MeitouOverviewTab, id, label, isActive, onClick, tooltip, order, isVisible)`: adds a toolbar button at the top of any Overview window tab (`Map`, `Faction`, `Research`, `Crafting`, `Squads`, `Dialogue`, `Ai`, `Clan`, `Market`); multiple mods stack left to right sorted by `order`, and the strip is omitted when no visible button targets the active tab.
- `AddPortraitOverlay(draw)` / `AddSquadTabBadge(draw)`: draws overlays on squad portraits and tabs.
- `AddPanel(id, MeitouPanelOptions, draw)`: registers a standalone draggable, Esc-closable floating Meitou window opened/closed via `ModContext.Interface.OpenWindow(id)` / `CloseWindow(id)` / `IsWindowOpen(id)`. With `HoldPause` the game is paused while it is open, as under the settings panel; a multiplayer client's game goes on.

Existing `UiRegistration` hooks (`AddCharacterPanelLines`, `AddCharacterStatus`, `AddBuildingActions`, `AddBuildingRows`, `AddTownPanelLines`, `AddJobPanelButtons`, `AddMedicalMeter`) continue working automatically inside the native Meitou HUD docks.

## `IMeitouCanvas` Primitives

`Plate`, `PaperCard`, `Well`, `Rule`, `Fill`, `Text`, `MeasureText`, `FitText`, `KeyValue`, `StatRow`, `Button`, `PaperButton`, `ImageButton`, `StanceToggle`, `Tick`, `Slider`, `ProgressBar`, `Bar`, `MedicalBar`, `Image`, `BeginScrollWell` / `EndScrollWell`, `Tooltip`.

- Units: rectangles, positions and measured widths are framebuffer pixels; text sizes, radii, border widths, `MeitouDockOptions` and `Measure` are
  logical units. Pixels are logical units times `ui.Scale` (the HUD's scale times the player's scale of the dock; `ctx.Scale` is the HUD's alone);
  text also grows with the player's Font size.
- `Fill(rect, colour, radius, border, borderWidth)`: a rectangle in any colour (RGBA, `0..1`).
- `Bar(id, rect, fraction, colour, back, radius)`: a meter in any colour in the clean bars' look; its fill moves smoothly, so keep one `id` per
  value shown.
- `Image(file, rect, tint)`: a PNG (or DDS) of the mod stretched to `rect`, its colours times `tint`. `file` is relative to the mod's folder
  (`context.Folder`) and cannot lead out of it; at most 8 MB, 1024 pixels a side and 64 different files per mod. It is read when first drawn, kept
  as long as the HUD, and scaled down through mip levels. A file that cannot be shown is logged once and draws nothing.
- `ImageButton(id, rect, file, disabled, tint, tooltip)`: an `Image` as a button with no plate; hover and press show a dark backing behind it,
  disabled dims it. Returns `MeitouClick.Left` (on the release), `Right` (on the press) or `None`; neither click reaches the world.
- `MeasureText(text, size, uppercase)` and `FitText(text, width, size, uppercase)` (cut with an ellipsis) match `Text` with the same arguments.

Between `BeginScrollWell` and `EndScrollWell` (and in a dock or panel, which is clipped to its rect) a button, slider, tick or tooltip takes the
pointer only where it is visible, inside the clip ([kit input](meitou-ui.md#surfaces)).

All callbacks receive a read-only `MeitouHudContext` (`Snapshot`, `Lead`, `SelectedBuildingKey`, viewport size, scale, `Enqueue(SimCommand)`).
A callback that throws turns off only its own piece, with a log line naming the mod and the piece.

`Fill`, `Bar`, `Image`, `ImageButton`, `MeasureText`, `FitText`, `Bare`, `Measure`, `Placeholder`, the dock's rectangle, `Active` and `IsHudDockShown` raise no
`apiVersion`: a mod using them sets `gameVersion` ([versioning](modding.md#versioning)).

## C# Example

```csharp
context.MeitouUi.AddHudDock("clock", new MeitouDockOptions("Clock", Width: 180, Height: 44), (ctx, ui, rect) =>
{
    float pad = 10 * ui.Scale;
    ui.KeyValue(new UiRect(rect.X + pad, rect.Y + pad, rect.Width - 2 * pad, 24 * ui.Scale), "Day", ctx.Snapshot.Clock.Day.ToString());
});
```

A bare row of icons, shown only while a character is selected (`ToggleLamp` and `Blow` are the mod's own):

```csharp
var options = new MeitouDockOptions("Signals", Width: 72, Height: 32, Anchor: HudAnchor.BottomCenter, OffsetX: 0, OffsetY: -200)
{
    Bare = () => true,
    Measure = ctx => ctx.Lead is null ? null : new Vector2(72, 32),
};
context.MeitouUi.AddHudDock("signals", options, (ctx, ui, rect) =>
{
    var icon = new UiRect(rect.X, rect.Y, rect.Height, rect.Height);
    if (ui.ImageButton("lamp", icon, "icons/lamp.png", tooltip: "Lamp") == MeitouClick.Left) ToggleLamp(ctx.Lead!.Id);
    if (ui.ImageButton("horn", icon with { X = rect.X + 40 * ui.Scale }, "icons/horn.png", tooltip: "Horn") == MeitouClick.Left) Blow(ctx.Lead!.Id);
});
```

## KenshiLua Example (`meitou.ui`)

```lua
meitou.ui.pill("hello", "Status: OK", function()
    KenshiLua.log("Pill clicked")
end)
meitou.ui.inspector("karma", "Karma", "+12")
```

At most 24 widgets of one Lua mod show at once (`meitou.ui.pill`, `meitou.ui.inspector`, `meitou.ui.dock`, `meitou.ui.panel`). Calling one
again with the same id changes the widget in place, and `meitou.ui.remove(id)` takes it off and frees its row.
