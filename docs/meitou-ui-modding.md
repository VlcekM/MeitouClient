# Meitou UI Modding

Reference for extending the native GPU Meitou HUD (`UiMode.Meitou`) without MyGUI XML. Available from `ModApi.Version = 7` via `ModContext.MeitouUi` (C#) and `meitou.ui` (KenshiLua).

## Design Tokens & Themes (`ui-theme.json`)

Built-in themes: `meitou` (`Meitou Rust`), `dark-iron` (`Dark Iron`), `bleached-parchment` (`Bleached Parchment`), `high-contrast` (`High Contrast`).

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

## HUD Seams & Anchors

- `AddHudDock(id, MeitouDockOptions, draw)`: registers a floating HUD card (`<modId>:<id>`), automatically enrolled in HUD Edit Mode (movable, scalable `75%..150%`, show/hide, persisted in `meitou.user.json` and `MH1:` share codes).
- `AddInspectorDrawer(id, caption, draw)` / `AddInspectorSection(target, order, draw)`: adds drawers or inline sections to Character or Building inspector modes.
- `AddUtilityPill(id, order, draw)`: adds compact pills above the Command Dock utility strip.
- `AddNavButton(...)`, `AddStanceToggle(...)`, `AddFieldAction(...)`: extends Command Dock columns.
- `AddPortraitOverlay(draw)` / `AddSquadTabBadge(draw)`: draws overlays on squad portraits and tabs.
- `AddPanel(id, MeitouPanelOptions, draw)`: registers a standalone draggable, Esc-closable, optional `HoldPause` floating Meitou window opened/closed via `ModContext.Interface.OpenWindow(id)` / `CloseWindow(id)` / `IsWindowOpen(id)`.

Existing `UiRegistration` hooks (`AddCharacterPanelLines`, `AddCharacterStatus`, `AddBuildingActions`, `AddBuildingRows`, `AddTownPanelLines`, `AddJobPanelButtons`, `AddMedicalMeter`) continue working automatically inside the native Meitou HUD docks.

## `IMeitouCanvas` Primitives

`Plate`, `PaperCard`, `Well`, `Rule`, `Text`, `KeyValue`, `StatRow`, `Button`, `PaperButton`, `StanceToggle`, `Tick`, `Slider`, `ProgressBar`, `MedicalBar`, `BeginScrollWell` / `EndScrollWell`, `Tooltip`.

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
