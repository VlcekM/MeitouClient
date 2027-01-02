# MeitouClient

C# / .NET 11 reimplementation of the Kenshi engine (namespace `Meitou`), GPL-3.0-or-later. Goal: a
drop-in replacement that runs original content and mods unchanged.

`CLAUDE.md` is canonical; keep `AGENTS.md` identical whenever either file changes.

## Research notes: read and keep them current

- Keep all `.md` files as small as possible: concise facts and instructions, no repetition or filler.
- Start with the compact [docs/README.md](docs/README.md) index, then read only the topic/sections needed.
  Format knowledge lives in `docs/formats/`
  ([overview](docs/formats/overview.md), [FCS .mod/.base](docs/formats/fcs-mod.md)).
- Whenever you learn something about the original game's files or behaviour (a field's meaning, a
  layout, a merge rule, a disproved guess), write it into the matching doc in the same change.
  Create a new doc in `docs/formats/` for a new format and link it from `docs/README.md`.
- Evidence names only what a reader can get: the game's files, the repo, the bench's published save. A local save, file or uncommitted script is
  described instead, never named: where and when the scene is, what is in it, the camera.
- Mark each claim **Verified** (say against which files and how) or **Observed**. Don't promote a guess to Verified
  without a test that checks it.
- Don't write unknowns, open questions or guesses into the docs. When the original's behaviour is unknown, work it out
  (decompile, game data, the Kenshi harness) before implementing, and implement it faithfully from the start, not as a
  stand-in to fix later. If it can't be worked out in the task, tell the user instead of documenting the gap.

- Document current contracts, facts and evidence. Do not append development
  narration, progress diaries, completed plans, merge history or raw benchmark logs. Keep one
  authoritative description per fact and link to it; Git retains historical implementation details.

## Layout

- `src`: Core (shared with the launcher), Data (formats and pure rules), Simulation (the headless world: never references Game), Lua (the
  sandboxed KenshiLua runtime on MoonSharp), Game (the executable `MeitouClient`). Tests, tools and the viewer reference Game.
  Metal code compiles where `MeitouMetal` is set (macOS).
- `analyzers`: Roslyn analyzers the build runs on src and the launcher (wired in `Directory.Build.targets`): the localisation rules MEI0001
  (`$"..."` text), MEI0002 (missing translation) and MEI0003 (catalog entry entered twice).
- Folders are feature slices and the namespace follows the folder (`Simulation/Population` is `Meitou.Simulation.Population`); a
  project's kernel types sit at its root. `Game/Mods` and `Simulation/Mods` keep `Meitou.Modding`: the contract's UI-free part is in
  Simulation, forwarded from the game ([modding](docs/modding.md#assemblies)).
- Never name a folder like a type: the namespace captures the name (`World`, `Orders`, `Inventory` are types).
- Don't add partial files to a class: a feature with state of its own is its own class. `partial` is for platform splits
  (`GameHost.Metal.cs`); the existing partial hosts are being broken up.

## Game assets

- Never commit original game files or content dumps. `.gitignore` blocks asset extensions.
- The install is found via `KENSHI_PATH` or a git-ignored `meitou.local.json`; never hardcode a path.
  Tests needing the game use `Assert.SkipWhen(GameInstall.Locate() is null, ...)`.
- Clean-room readers for Havok, PhysX and Wwise formats; don't link their SDKs or ship their DLLs.

## Reverse engineering

- We may decompile/disassemble the original binaries (for interoperability) to learn **facts**: formats,
  enum values, merge rules, formulas, constants. Write those facts into `docs/` in our own words,
  citing the source (e.g. "FCS `GameData.load`").
- Decompiled or disassembled output **never enters the repo**, and code is never copied or
  line-by-line translated from it. Keep it in the scratchpad / outside the working tree. Implement
  from the docs.
- Exception: identifiers that are part of a file format (enum names and their numbers, field names,
  magic values) are facts and may be transcribed, e.g. `FcsRecordType` from the editor's `itemType`.
  Logic may not.
- The mod editor is .NET: `ilspycmd -p -o <dir outside the repo> "<Kenshi>/forgotten construction set.exe"`
  (`dotnet tool install -g ilspycmd`). Its `GameData` class is the reference for the `.mod` format.

## Code style

- Keep methods short: one job each, roughly a screen at most. Split a longer method into named steps (its body reads as a list of
  calls), and split one you're editing when it has grown past that. Keep every comment that records a fact next to its code.
- Regions: a class with more than one responsibility gets one `#region` per responsibility, not nested. A region's fields and
  constants sit at its top, then its entry points, then their private steps; never fields between or after methods. A region whose
  state no other region touches becomes a class of its own.
- Doc comments: `/// <summary>`, the text, `/// </summary>` on separate lines, for every member including fields; the text
  wrapped at ~150. A summary sits directly on its member, never above a `//` comment or another member.
- Whitespace: a blank line between logical groups (setup, each decision, each group of side effects, the return); a comment that
  opens a group has a blank line before it. One statement per line.
- `if`: a short single-statement body stays on the `if` line (`if (x is null) return;`, the line ~120 at most); a longer one
  goes on the next line; a body of more statements, or spanning lines, goes in braces on their own lines. `try`/`catch`/`finally`
  bodies always in braces on their own lines. Guard clauses first, then the main path unindented.
- Lines: wrap past ~150, preferably by naming a local; a repeated long expression becomes a helper. A lambda longer than a line
  becomes a named method (method group) or a statement lambda laid out like a method. Chained `?:` and LINQ calls one per line.
- One rule, one place: before writing logic, search for code that already answers the same question (a helper, or copies written
  inline). Call the helper; where there are only copies, make one helper and move them onto it. Never add another copy: a fix lands in
  one and misses the rest. Copies that must stay apart (code mirroring two distinct functions of the original game, a platform split)
  say so in a comment.
- Merged code (a PR, another branch, a contributor's patch, a port) follows these rules too: bring it up to them while merging,
  without changing its behaviour.

## Branches

- After merging a branch into master, remove its worktree (`git worktree remove`) and delete the branch
  (`git branch -d`) without asking, once the worktree has no uncommitted work.

## Rendering on both backends

- A change to what is drawn (a new effect, pass, shader, particle use, setting or preset entry) is implemented for Metal too, where
  Metal can do it, even when nobody can test on a Mac: then something that misbehaves on Metal gets noticed, where something missing
  does not. At least check that the `-p:MeitouMetal=true` build passes, and say in the change that the Metal side is untested.
- That build does not check shaders: Metal's are translated from the GLSL when the game runs, and one spirv-cross cannot translate ends the
  game on a Mac when its feature first runs. A new or changed compute kernel passes `MetalComputeKernelTests` (it runs on every platform:
  `dotnet test --filter "FullyQualifiedName~MetalComputeKernelTests"`); keep a kernel as a static string so the test finds it, or add the
  kernel a method builds to the test. What the translation cannot take is listed in [the Metal backend](docs/metal-backend.md).
- Host code goes into a class both loops use (as `SettingsHost` and `LoadingHost`), never into `GameLoop` or `MetalGameLoop` alone: the two are
  being merged. What differs by renderer goes behind `IGameRenderer`.
- Where Metal can't do it, say so: a Metal note in the feature's doc and, for a setting, `LauncherSchema`'s Vulkan-only mark, which takes its row
  out of the launcher and the game on Metal.
- Avoid fat uber-shaders (register pressure on Metal and iGPUs): never gate heavy shader work (extra texture reads, loops, raymarches,
  `kenshiShadow`, `atmoSkySeen`, `atmoVolume`, `giIrradiance`) or distinct draw modes (world vs studio/portrait/icon, ground vs rock,
  shadowed vs unshadowed) behind a runtime uniform/bitmask branch in a hot fragment shader — compile them out with `#define` variants or
  split the pass/program. Keep variant axes coarse and fixed during gameplay (per-tier, per-setting, per-pass, or per-draw-kind — never
  switch world mesh/character/terrain shaders on dynamic mid-gameplay state like live weather or lamps unless every GPU pipeline for both
  variants is pre-built under the loading screen) so pipeline counts stay small and gameplay never stalls on pipeline creation; precompile
  the active default variant. In world fragment shaders, keep live ranges short around heavy lookups, avoid loop-indexed local arrays
  (they spill on Metal), and mark 16-bit-safe colour/weight/mask locals `HALF` ([Half precision](docs/metal-backend.md#half-precision)).
  A feature that looks free on desktop Vulkan can still spill registers on Apple GPUs; never justify keeping dead paths compiled in from
  a Vulkan-only measurement. `ShaderComplexityTests` enforces SPIR-V instruction and texture-sample ceilings on the active High-tier world
  fragment shaders and verifies that compile-time specializations shrink SPIR-V.
- macOS serves a window's events only from the main thread, the one that loads and draws, and shows the game as not responding after about
  2 s without them. Code that can hold that thread for over a second (a load step, a wait loop, a first-use build in the frame) follows
  [The window on macOS](docs/metal-backend.md#the-window-on-macos); so does any change to how the game's window is shown or goes full screen.

## Graphics presets

- The quality tiers (`QualityTiers`) are the one source of what a preset sets: the in-game menu, the launcher's preset row and the
  launcher benchmark apply the same tables. A new graphics setting that changes quality or cost is a tier row (each tier's value from a
  measurement, not a guess); one that does not is the look's or listed in `QualityTiers.OutsideTiers` with why. A Faithful / Meitou
  switch is in the shared catalogue (`Enhancements`), so the Faithful look turns it off on both backends, unless it only saves work
  (`LookPresets.PerformanceSwitches`). `LauncherSchemaTests` fails on a setting placed on neither axis ([native-ui](docs/native-ui.md), "Quality").

## Optional fixes

- Never change intentional original behaviour or vanilla bugs unconditionally: verify whether the original game behaves the same way before
  changing it, gate any divergence behind a `Fixes` setting (`WorldSwitch` / `UserConfig` with `Remaster: true` so Faithful turns it off),
  and document both the original behaviour and the fix in [optional-fixes](docs/optional-fixes.md).
- Reserve plain bug fixes (and plain "Fixed ..." changelog wording) for Meitou's own regressions against the original; in `CHANGELOG.md`,
  describe optional fixes as optional settings so players know Faithful mode keeps the original behaviour.

## Player-facing text

- Meitou's own texts go through `Loc.Tr` (placeholders `{1}`, never concatenation or `$"..."`) and need a translation in every built-in
  catalog (the build fails without one: MEI0002), written by hand: no machine translation ([localisation](docs/formats/localisation.md)).

## Meitou UI styling

- Never draw vertical white or bright accent bars along the left edge of active/selected list rows or navigation items; indicate selection
  with the row's background fill, border rim, and text brightness instead.

## Server options

- Every dedicated-server option is both a launch flag and a key of `meitou.server.json` (the flag's name in camelCase), listed once in
  `ServerConfigFile.Options`; a flag on the command line overrides the file's key. Add, rename or remove both together, with
  [launch options](docs/launch-options.md) and [server config](docs/dedicated-server.md#server-config).

## Code mods

- Contract: [docs/modding.md](docs/modding.md) and [docs/modding-dependencies.md](docs/modding-dependencies.md). A change to
  `CodeModManifest`, `ModHost` or `ModContext` updates them; bump `ModApi.Version` when an older game would misread the manifest.
- A hook covers its whole subject: every path into it in the code, not only the one that prompted it. Several mods can register it at
  once and each has its say, in load order (a filter is handed the answer before it); only a hook meant to let one mod take something
  (a key press, a click, a dialogue token) stops at the first that does, and only a numbered type (a job or goal type) belongs to one
  mod. A simulation hook keeps its mods in the shared holders (`SerialHooks`, `ParallelHooks`), which keep that order and switch off a
  mod that throws. Widen an existing hook before adding a new one, keeping built mods working
  ([API compatibility](docs/modding.md#api-compatibility)).
- A public method or constructor that gains a parameter keeps its old signature as a forwarding overload; the build fails on any public
  member gone since the last release unless `CompatibilitySuppressions.xml` lists it ([API compatibility](docs/modding.md#api-compatibility)).

## Changelogs

- A release's section in `CHANGELOG.md` or `launcher/CHANGELOG.md` is exhaustive: every player- or modder-visible change since the previous
  full release (go through `git log <last tag>..HEAD`), grouped under `### Category` subheadings (as in `v0.37.0`, e.g. `### Multiplayer`,
  `### Gameplay and controls`, `### Graphics and loading`) with short `- ` bullets and issue numbers, rather than inline `Category:` prefixes
  (omit subheadings only for tiny single-topic releases). Leave out only internal work (CI, probes, control-channel tooling, docs,
  refactors) and changes reverted in the same range.
- Keep each `- ` bullet short (1-2 lines, ~120-160 chars at most): split a crowded area into separate bullets rather than packing many
  clauses into one long line, and state each change briefly without implementation details.

## Running the game

- Agents run the game with `--no-gpu --low-end --texture-quality 4` and drive it through the local TCP socket (`--control-port <port>`) ([agent playtest](docs/agent-playtest.md),
  [without a GPU](docs/launch-options.md#without-a-gpu)). `--headless` (drawn offscreen on the GPU) only when a picture is needed; windowed only
  when the user asks.
- Drive original Kenshi through [KenshiHarness TCP](tools/KenshiHarness/README.md#tcp-control). Use the installed `kh.exe` for start, stop and local diagnostics.
- Don't use `meitou-tools probe`: to look into a save, load it in the game (`--no-gpu --load <save folder>`) and query the TCP socket.

## Build

- Get the user's explicit approval before adding tests, including new cases in existing tests.
  Explain briefly what they would catch and why existing coverage is insufficient; wait for approval.

`dotnet build`, `dotnet test`, `dotnet run --project tools/Meitou.Tools`. Warnings are errors. Naming follows `.editorconfig` and the build enforces it (IDE1006): private fields `_camelCase`, private static `s_camelCase`, static readonly and non-private fields PascalCase, locals, parameters and local constants camelCase; Metal-only code is checked by the `-p:MeitouMetal=true` build. Tests that need the game, a GPU or
long runs are marked `[Slow]`; tests that assert a timing are marked `[Bench]` (they fail on a loaded machine). The quick run while
iterating is `dotnet test --filter "Category!=Slow&Category!=Bench"`; the full run before committing.
