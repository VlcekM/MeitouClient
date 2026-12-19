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
- `AddHudDockOption(dockId, MeitouDockOption)` (or `MeitouDockOptions.EditOptions`): attaches modular toggle or cycling controls with hover tooltips directly near the dock in HUD Edit Mode (`MeitouDockOption.Toggle(...)`, `MeitouDockOption.Cycle(...)`). Works on both mod-registered docks and built-in dock IDs (`left-inspector`, `squad`, `right-command`, `outpost`, `banners`, `paused-banner`, `chat`).
- `AddInspectorDrawer(id, caption, draw)` / `AddInspectorSection(target, order, draw)`: adds drawers or inline sections to Character or Building inspector modes.
- `AddUtilityPill(id, order, draw)`: adds compact pills above the Command Dock utility strip. The strip lies outside the dock's hit area, so
  each interactive widget a pill draws (`Button`, `StanceToggle`, `Tick`, ...) registers its own rectangle: presses on it reach it, and the
  rest of the strip stays open to the world.
- `AddNavButton(...)`, `AddStanceToggle(...)`, `AddFieldAction(...)`: extends Command Dock columns.
- `AddOverviewTabButton(MeitouOverviewTab, id, label, isActive, onClick, tooltip, order, isVisible)`: adds a toolbar button at the top of any Overview window tab (`Map`, `Faction`, `Research`, `Crafting`, `Squads`, `Dialogue`, `Ai`, `Clan`, `Market`); multiple mods stack left to right sorted by `order`, and the strip is omitted when no visible button targets the active tab.
- `AddPortraitOverlay(draw)` / `AddSquadTabBadge(draw)`: draws overlays on squad portraits and tabs.
- `AddPanel(id, MeitouPanelOptions, draw)`: registers a standalone draggable, Esc-closable, optional `HoldPause` floating Meitou window opened/closed via `ModContext.Interface.OpenWindow(id)` / `CloseWindow(id)` / `IsWindowOpen(id)`.

Existing `UiRegistration` hooks (`AddCharacterPanelLines`, `AddCharacterStatus`, `AddBuildingActions`, `AddBuildingRows`, `AddTownPanelLines`, `AddJobPanelButtons`, `AddMedicalMeter`) continue working automatically inside the native Meitou HUD docks.

## `IMeitouCanvas` Primitives

`Plate`, `PaperCard`, `Well`, `Rule`, `Text`, `KeyValue`, `StatRow`, `Button`, `PaperButton`, `StanceToggle`, `Tick`, `Slider`, `ProgressBar`, `MedicalBar`, `BeginScrollWell` / `EndScrollWell`, `Tooltip`.
Between `BeginScrollWell` and `EndScrollWell` (and in a dock or panel, which is clipped to its rect) a button, slider, tick or tooltip takes the
pointer only where it is visible, inside the clip ([kit input](meitou-ui.md#surfaces)).

All callbacks receive a read-only `MeitouHudContext` (`Snapshot`, `Lead`, `SelectedBuildingKey`, viewport size, scale, `Enqueue(SimCommand)`). Any throwing callback is isolated per seam via `CodeModFaults`.

## C# Example

```csharp
context.MeitouUi.AddHudDock("clock", new MeitouDockOptions("Wind", Width: 180, Height: 48, Anchor: HudAnchor.TopRight), (ctx, ui) =>
{
    ui.KeyValue(new UiRect(10, 10, 160, 24), "Day", ctx.Snapshot.Clock.Day.ToString());
});
```

## KenshiLua Example (`meitou.ui`)

```lua
meitou.ui.pill("hello", "Status: OK", function()
    KenshiLua.log("Pill clicked")
end)
meitou.ui.inspector("karma", "Karma", "+12")
```

Bounded to 24 widgets per Lua mod (`meitou.ui.pill`, `meitou.ui.inspector`, `meitou.ui.dock`, `meitou.ui.panel`, `meitou.ui.remove`).
