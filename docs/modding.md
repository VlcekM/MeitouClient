# Code mods (C#)

**Status: implemented, code-mod API version 11 (1 to 10 still run; [Versioning](#versioning)).** Meitou's own in-process loader,
Lib.Harmony shipped by the game as the sanctioned patching library, and a registration surface kept to the cases where a patch would silently
break an invariant. No BepInEx.
RE_Kenshi plugin DLLs are never loaded: wishlist plugins get built in, or ported to this API as workshop mods of their own ([rekenshi](formats/rekenshi.md)). Code:
`src/Meitou.Game/Mods` (contract and loader), `src/Meitou.Simulation/Mods` (the contract's UI-free part, [Assemblies](#assemblies)), `GameMods`
(host wiring), `SimulationExtensions` (engine hooks).

## Why this shape

- **Not BepInEx.** Its chainloader discovers plugins from its own folder, not `mods.cfg`, so code mods would not enable, disable or order
  with their data mod. It injects via Doorstop (proxy DLL on Windows, `LD_PRELOAD`/`DYLD_INSERT_LIBRARIES` on Unix), which fights the
  launcher and the signed macOS build when the host is ours. **Observed**
  ([BepInEx.Utility.IL2CPP r2](https://github.com/BepInEx/BepInEx.Utility.IL2CPP/releases/tag/r2), 2026-06): BepInEx 6 had no stable
  release; downstream projects built on `be.*` builds.
- **Harmony is not an alternative to an API.** It works on the game's JIT publish whether blessed or not, so the decision is only what the
  engine promises beyond raw patching. **Observed** (2026-11-11, scratch app, win-x64, tiered compilation off): Lib.Harmony 2.4.3
  throws `PlatformNotSupportedException` ("CoreCLR version 11.0.0 is not supported") on .NET 11; 3.0.0-rc.5 patches (prefix, postfix,
  unpatch), and code compiled against 2.4.3 runs unchanged on the 3.0.0-rc.5 `0Harmony.dll`. 3.0.0-rc.7 patches the same way on the .NET 11.0.0
  release (2026-11-18, same setup).
- **No accessor mirrors.** Mods reference `Meitou.*` assemblies directly, as a patch needs the types anyway. Compatibility is per game
  version (RimWorld's model).

## Writing a mod

A class library matching the release's runtime: `net10.0` for legacy macOS, `net11.0` for standard builds on every platform
(`net10.0` everywhere before the .NET 11 move, 2026-11-11), referencing that platform release's `MeitouClient.dll`
(the game: the mod contract `Meitou.Modding`, the interface `Meitou.Game.Ui`), `Meitou.Simulation.dll`, `Meitou.Core.dll`,
`Meitou.Data.dll` and `0Harmony.dll`, all with `Private="false"`: the game supplies them. Releases after v0.17.1 ship these four Meitou
assemblies, not the earlier eleven, and most namespaces follow folders (`Meitou.Simulation.Population`, `Meitou.Game.Rendering.Terrain`):
a code mod built against v0.17.1 or earlier must be rebuilt. The references come from a release folder or, without a game install, from
the release's [reference package](#reference-package).

```csharp
public sealed class MyMod : IMod
{
    public void Initialize(ModContext c)
    {
        c.AddSystem("counter", ctx => new CounterSystem(), SystemAnchor.AfterPart(StandardParts.Combat));
        c.AddDialogueCondition(1100, check => check.Matches(/* computed answer */ true));
        c.Harmony.PatchAll(typeof(MyMod).Assembly);
    }
}
```

Folder: `mods/MyMod/MyMod.mod` (the data mod, may be empty of records), `meitou.json`, `MyMod.dll`.

### Reference package

Every full release pushes `Meitou.References` to nuget.org, versioned as the release (`tools/scripts/package-references.ps1`; `release.yml`
pushes it after publishing through nuget.org's trusted publishing, and a release goes out without it when it fails to build; nightlies
push none). A mod's project references it and needs nothing else:

```xml
<PackageReference Include="Meitou.References" Version="<game version>" />
```

For `net11.0` (standard builds) and `net10.0` (legacy macOS builds), its `assemblies/<framework>/ref/` folder holds the compiler's reference
assemblies of the four Meitou assemblies (their public API; the internals two of them keep for the game's tools and tests stay out of a
mod's reach) beside the game's own builds of its other managed libraries (`0Harmony`, Bepu, DotRecast, Silk.NET and the rest), which the
compiler needs for any member typed in one of them. The Meitou assemblies carry the release's version like the game's; the game binds a mod
to its own assemblies whatever version the mod was compiled against ([Loading](#loading)), so `gameVersion` is what ties a mod to releases.
The game never loads these copies: the Meitou ones are reference assemblies .NET refuses to run, and the libraries are always taken from
the game ([Loading](#loading)). The Metal backend's types (macOS builds only) are not in the package.

- NuGet imports the package's `build/Meitou.References.targets` into the project, which references every assembly of the set for the
  mod's `TargetFramework`, with `Private="false"`. The assemblies are not under the package's `lib/` or `ref/`, which NuGet would reference
  by itself; another `TargetFramework` (`net9.0`, `net11.0-windows`) is an error naming the two.
- `publicized/` beside `ref/` holds the four Meitou assemblies with every type and member public (compiler-generated members and explicit
  interface implementations left as they are), method bodies replaced by a throw and resources dropped, made by `tools/Meitou.ReferencePack` with
  BepInEx.AssemblyPublicizer (MIT, on AsmResolver, MIT); the targets take its libraries from `ref/`. `<MeitouPublicized>true</MeitouPublicized>`,
  set anywhere in the project, makes the targets reference this set and compile in `Meitou.IgnoresAccessChecksTo.cs`, which declares
  `IgnoresAccessChecksTo` for the four Meitou assemblies in the mod's own assembly: .NET then lets the mod reach their non-public members.
  A mod that already declares the attribute itself (a publicizer package does) leaves `MeitouPublicized` unset.
- Internals change between releases without notice: a mod using them should name its `gameVersion` in `meitou.json`.
- `THIRD_PARTY_NOTICES.md` and `licenses/` in the package carry the libraries' licences.
- **Observed** (2026-11-18, win-x64, a package built locally and restored from a folder feed): a `net11.0` and a `net10.0` mod implementing
  `IMod`, calling `ModContext.Harmony` and reading `VulkanDevice.Vk` (a Silk.NET type) compile with the `PackageReference` alone, and no
  package file is copied to their output; loading a Meitou file of the package throws `BadImageFormatException`. A mod calling an internal
  static of `Meitou.Data` and naming an internal type of `Meitou.Simulation` compiles only with `MeitouPublicized`, and the call then runs
  against the real `net11.0` assemblies.

## Discovery

- A mod carries code when its folder has `meitou.json`: `{ "id", "apiVersion", "assemblies": ["Foo.dll"], "entry": "Foo.FooMod" }`
  (`CodeModManifest`). `id`: letters, digits, `. _ -`, at most 64; it keys the mod's save data, Harmony instance and log lines.
  `assemblies`: DLL file names in the mod folder, loaded in order. `entry`: the full name of the `IMod` type. Comments and trailing
  commas are allowed. API 2 adds optional `version`, `dependencies`, `loadAfter`, `incompatible`, `gameVersion` and `replacesScripts`
  ([dependencies](modding-dependencies.md)). Optional `lighting`: the mod's lighting hook ("Lighting hooks" below). Optional
  `characterSurface`: the mod's character surface hook ("Character surface hooks" below). Optional `serverOnly`: `true` marks a
  [server-only plugin](#server-only-plugins) (requires `apiVersion` 11 or higher).
- `ModInfo.HasCode` reports it beside `HasNativePlugin`; the launcher marks such mods.
- Load set: the enabled mods of `mods.cfg` in order, filtered to those with a manifest; on `--server`, followed by standalone plugins in
  the server plugins folder (`<data>/plugins` by default, or `--plugins-dir`). A disabled mod's DLL is never opened. Changes take
  effect at the next launch, like data mods. A `serverOnly` mod is never loaded on multiplayer replica clients (`--connect`, `--bots`).
- A code mod whose feature Meitou has built in (`BuiltInMods`, [rekenshi](formats/rekenshi.md): the `player-only-xp` port) is left out
  of the load set and counted as disabled.

## Trust

A workshop DLL is arbitrary code running as the user, as with RE_Kenshi. No sandboxing: .NET has none. Installing and enabling a code mod
is the consent, as in RimWorld: the game loads every enabled code mod's code, with no allow list or question. An older game's
`trustedCodeMods` in `meitou.user.json` is no longer read.

## What servers check

A `--server --listen` server and its clients must run the same mods: each side hashes its load order into a manifest, and a hello whose hash is not
the server's is refused with the server's manifest, so the client can show what differs ([replication](replication.md#mod-parity)). What counts, per mod:
its `.mod` file, the `leveldata` folder, `.xml` collision files, every `*.lua` script and, for a code mod, its `meitou.json` and root-level DLLs
(`.so`, `.dylib`), each by SHA-256 of the bytes; plus the load order, the game's build, the settings the replica's own data depends on and the
fingerprints of what the code mods' data phases changed. A code mod is therefore the same code on both sides, not merely the same name. The client
fetches executable mods only through Steam and checks the result against the server's digests. Direct server downloads are restricted
to [data packages](replication.md#mod-parity). Mods marked `"serverOnly": true` (and standalone plugins in `--plugins-dir`) are excluded
from the parity manifest and hash: they run only on the simulation host, so installing or updating them never requires clients to install
or update anything.

## Server-only plugins

A code mod with `"serverOnly": true` and `"apiVersion": 11` in `meitou.json` runs server-side gameplay rules without requiring clients to
install or update the mod. Its effects reach multiplayer clients solely through standard simulation replication (inventory, equipment,
appearance, health, stats, world states, chat, and vanilla sounds).

- **Install and update without touching clients or `/kenshi`.** Place each plugin in its own subfolder under the server's plugins folder
  (`<MEITOU_DATA_DIR>/plugins/<PluginName>/`, `/data/plugins/<PluginName>/` in the Docker image, or `--plugins-dir <dir>` / `pluginsDir`
  in `meitou.server.json`; `--plugins-dir off` disables it). Plugins in that folder do not need a `.mod` file or a `mods.cfg` entry, load
  after `mods.cfg` mods in deterministic order (sorted by folder name and arranged by dependencies when acyclic), and must set
  `"serverOnly": true`. A `serverOnly` mod may also live in `mods/<Name>/` (with or without an empty `.mod` file) and be enabled in
  `mods.cfg`; it is still skipped on `--connect` clients and excluded from mod parity.
- **Contract enforced at load.** A `serverOnly` plugin is refused if it ships `.mod` records, `leveldata/` files, `*.lua` scripts,
  collision `*.xml` files, `lighting` / `characterSurface` hooks, or implements `IModDataPhase`. Calling client-only or client-synced
  registrations on `ModContext` (UI, rendering, shaders, key actions, custom record types, equipment slots, skills, status effects, wear
  rules, custom jobs/goals, `RegisterCommand`, `RegisterSnapshotExtra`, `Terrain`, `Maps`, `Navigation`) throws `InvalidOperationException`
  and refuses the plugin. A regular (non-`serverOnly`) mod cannot have a required dependency on a `serverOnly` plugin.
- **Allowed APIs.** `AddSystem` (including simulation observers such as `ICharacterSpawnObserver`, `ICombatHitObserver`, `ITradeObserver`,
  `IRaidObserver`, `IModSaveData`, `IStateHashed`), `AddWorldState`, `AddDialogueCondition`, `AddDialogueEffect`, `AddItemUse`,
  `AddSaveWritten`, `AddTelemetryProvider` (collected via `ModHost.CollectTelemetryJson` with per-provider and total byte caps and fault
  isolation), `AddConsoleCommand`, `AddDebugCommand`, `AddSettings`, `AddTranslations`, `Harmony`, `Dependency<T>`, `Enqueue`,
  `Log`/`LogError`, `Data`, `Population`, `RngPurpose`, and `ModContext.IsServerOnly`.
- **Example (boss respawn weapon downgrade).** Leaves a boss's first spawn unchanged; on each respawn (`spawn.IsUnique && spawn.IsRespawn`),
  rolls 25% to keep its Meitou weapon and 75% to replace its grade with Edge Type 3, synced automatically through equipment replication:

```csharp
public sealed class BossWeaponPlugin : IMod
{
    public void Initialize(ModContext c) =>
        c.AddSystem("boss-weapons", ctx => new BossWeaponSystem(ctx.Data, c.RngPurpose), SystemAnchor.End);
}

sealed class BossWeaponSystem(PopulationData data, RngPurpose purpose) : ICharacterSpawnObserver
{
    readonly WeaponGradeInfo? _edge3 = WeaponGrades.TryResolve(data.Db, "Edge Type 3", out var g) ? g : null;

    public void CharacterSpawned(World world, in CharacterSpawned spawn)
    {
        if (!spawn.IsUnique || !spawn.IsRespawn || _edge3 is not { } edge3) return;
        if (!world.Characters.TryResolveNext(spawn.Character, out int slot) || world.Characters.Cold(slot) is not { Inventory: { } inv } cold)
            return;

        ulong salt = (ulong)spawn.RespawnCount ^ Rng.StableHash(spawn.RecordId);
        if (Rng.Float(Rng.Hash(world.Seed, Rng.Key(spawn.Character), purpose, salt)) < 0.25f) return;

        bool changed = false;
        foreach (var item in inv.All())
        {
            if (WeaponGrades.IsMeitou(item) && WeaponGrades.Apply(item, in edge3)) changed = true;
        }
        if (changed) CharacterRefresh.Refresh(data, cold, CharacterRefreshKind.Equipment);
    }
}
```

`world.Seed` is the save's: a roll keyed on it and the tick comes out the same after every load. For a chance a player can try again (a
theft, a dialogue line), hash `world.RollSeed` instead, which is new at each load; keep `world.Seed` for what must stay as rolled (a layout, a
character's looks).

## Loading

- One non-collectible `AssemblyLoadContext` per mod (`ModLoadContext`), loaded once at startup; no unload or hot reload.
- Resolution by simple name: an assembly on the game's trusted platform list (`Meitou.*`, the framework, Bepu, `0Harmony`) comes from
  the game whatever version the mod asks for and even when the mod folder has a copy. .NET's default binding refuses a request above the
  game's version with `Could not load file or assembly ... cannot find the file specified`: a mod built against an unstamped local build
  (`MeitouClient` 1.0.0.0) on a 0.x release (**Observed**: issue #1294, StackSort on v0.22.2; a mod built against 1.0.0.0 then loads on a
  0.22.2 build). A member the game lacks then fails where it is bound ([Versioning](#versioning)). Anything else comes from the mod folder, so
  two mods may ship different versions of a library. Listing a game assembly in `assemblies` refuses the mod. Native libraries resolve from the mod folder first.
- Between the two: an assembly a declared dependency exports comes from that dependency's context, so a framework loads once
  ([dependencies](modding-dependencies.md#assembly-resolution)).
- **One Harmony, loaded by the game.** **Observed** ([pardeike/Harmony #741](https://github.com/pardeike/Harmony/issues/741), open since
  2025-10): outside Unity, Harmony loaded in several load contexts duplicates `HarmonySharedState`, and two mods can no longer patch the
  same method. The game references Lib.Harmony 3.0.0-rc.7 (`0Harmony.dll` with MonoMod merged in) and the resolution rule hands every mod
  that copy.
- Refusals, each a log line and a notice, the game going on: not allowed, unreadable manifest, other `apiVersion`, an id another mod
  took, a missing DLL, an entry type that is absent, not an `IMod` or without a public parameterless constructor, a throwing
  `Initialize`.
- Constraint: the game stays a JIT publish, never `PublishTrimmed`, `PublishAot` or single-file. **Verified**
  (`tools/scripts/package-release.ps1`): the game publishes self-contained with `MeitouClient.dll` (holding `Meitou.Modding`) and the
  other `Meitou.*.dll` beside the executable, and `meitou-tools` with it. **Observed** (2026-11-04, win-x64 publish of the three programs
  into one folder, before `Meitou.Modding.dll` was merged into the game): `0Harmony.dll` and `Meitou.Modding.dll` were there, the game's 228 files are byte-identical to a game-only publish, and the published `meitou-tools.exe mod-check` runs. Since the four-project layout
  (2026-11-08) the viewer and `meitou-tools` reference the game and bring copies of its runtimeconfig and deps, so the game publishes last;
  **Observed** (win-x64, tools then game into one folder): `MeitouClient.runtimeconfig.json` is the game's own.

### Assemblies

The namespace `Meitou.Modding` spans two assemblies. `Meitou.Simulation.dll` holds the types that name no interface, input or GPU type:
`ModApi`, `IModDataPhase` and `ModDataContext`, `IModSaveData`, `IModDependents`, the settings (`SettingAttribute`, `SettingsTabAttribute`,
`GraphicsTab`, `ModSetting`, `ModSettingKind`, `ModSettingsGroup`), `ModTerrain`, `ModMaps`, `ModNavigation`, `PlacementRule` and `PlacementAsk`.
`MeitouClient.dll` holds `IMod`, `ModContext` and the rest, whose members name the interface, input and renderer types, and forwards each moved
type to `Meitou.Simulation.dll` (`[TypeForwardedTo]`, `AssemblyInfo.cs`), so a mod built when they were in the game binds unchanged
(**Verified** by `ModContractForwardTests`).
Registration records into the mod's pending set only, so a mod's interface and GPU calls in `Initialize` succeed under `--no-gpu` as well
([launch options](launch-options.md#without-a-gpu); observed below for `MeitouUi`, `AddPostPass` and `AddKeyAction`).
**Observed** (2026-12-09, Linux, `--no-gpu --new-game`, scratch mods outside the repo): a mod built against the `Meitou.References` 0.26.2
reference set (data phase, `AddSettings`, `Terrain`, `Navigation`, `Lighting`, `Graphics`, `AddPostPass`, `AddKeyAction`) loads, and its
settings, terrain and navigation types resolve in `Meitou.Simulation`; a mod built against this build calling `MeitouUi.AddUtilityPill` and
`RegisterCommand` loads, its duplicate registration is refused, and the command it queued reached its system at the tick it named.

## Lifecycle

- `IMod.Initialize(ModContext)` runs once per session on the boot worker (`BootSimulation`), after the data load and mod merge and before
  the first world's systems, in `mods.cfg` order. Registering is only allowed inside it. A throw drops the mod's registrations and
  removes its Harmony patches (`UnpatchAll` of its id). Records are not changed in it: much is built from them by then, and the renderer reads
  them on other threads at the same time; change them in the [data phase](#data-phase).
- Worlds are built again for every new game and load, so systems are registered as factories and made per world.
- `ModContext`: `Id`, `Name`, `Folder`, `KenshiDataDir` (resolved read-only path to the active Kenshi `data` folder, null in data-free tests), `Manifest`, the merged `Data` (`GameDatabase`), `Population` (`PopulationData`), `Log`/`LogError`,
  `RngPurpose`, `Harmony`, `Tick`, `Enqueue(SimCommand)` and the `PostSound` calls ("Sounds" below) for the running world (a command dropped
  and logged before the first world; a queued order is the player's, so it leaves out the player's characters getting up, `OrderGiver`),
  `Dependency<T>(id)` and `HasDependency(id)` for declared dependencies ([dependencies](modding-dependencies.md#using-a-dependency)).
- `RngPurpose` is `StableHash(id) | 0x80000000` cast to `RngPurpose`, so it never equals a vanilla purpose.

### Data phase

- An entry type that implements `IModDataPhase`, directly or through a base class (generic or not) defined in the same assembly, gets
  `EditData(ModDataContext)` once per session while the game data is read: after every data file and translation is merged
  (`GameDatabase.Load`) and before the loader's own passes (wall masters, gear blueprints, docs/formats/fcs-mod.md), so before anything is
  built from the records, in `mods.cfg` order and before any mod's `Initialize`. One thread; nothing else reads the data yet. Which mods have
  one is read from the assemblies' metadata (no code run); a base class in another assembly (a framework's) does not give a mod a data phase,
  and only the mods found that way are called, whatever other mods are enabled. A loaded entry that is an `IModDataPhase` the scan did not
  find gets a log line saying its `EditData` does not run.
- Late pass: once every such mod's `EditData` has returned and been merged, each of those mods' `EditLateData(ModDataContext)` runs, in the
  same order, on a new context whose `Data` holds every mod's changes, so a mod can change records that mods below it in `mods.cfg` added
  (a mod's clips linked to races another mod makes in its data phase). It is a default interface method that does nothing: mods that leave it
  out are unchanged, and a mod built with it still loads on a game without the pass, where it is not called (name the releases that have it
  in `gameVersion` when the mod needs it). Its changes are checked and merged as `EditData`'s; a throw or a bad change refuses the mod, its
  first pass's changes staying merged. A mod skipped or refused in the first pass gets no late pass; one whose required dependency is
  refused in the late pass is skipped. The log names it "late data pass".
- `ModDataContext`: `Id`, `Name`, `Folder`, `Manifest`, `Log`/`LogError`, the merged `Data` to read (the files, translations
  and the earlier mods' changes), and changes in the form of a `.mod` file's records: `Edit(id)` (a change of a loaded record, returned to
  fill), `Add(id, type, name)`, `Remove(id)` and `Apply(FcsRecord)`, allowed only during `EditData` and `EditLateData` (later they throw).
  They are queued; when a pass returns they are copied and checked whole (an id on each, no null name, value, reference target or instance), then merged in
  order by the
  record rules of a data file listed after every loaded one ([fcs-mod](formats/fcs-mod.md#merging); the loader's byte rules for reading a
  file do not apply), counted as made by the mod's own `.mod` file (`ModifiedBy`, problems in `Issues`), which is not listed again in
  `GameDatabase.Files`. Writing to `Data` directly is unsupported: it is not checked, counted or in the navmesh key. Not offered: `Harmony`
  (patch in `Initialize`), saved settings and `Dependency<T>` (a framework cannot serve its dependents here). `Edit` and `Remove` take only a
  record loaded before the mod: change a record the mod adds on the object `Add` returned, and check `Data.Find` before changing one an
  earlier mod may have removed. A record's `Name` is in the player's language: compare ids or `BaseName`, as a change that hangs on `Name`
  differs between languages, and a server then refuses a player of another language.
- A throw in `EditData`, or a change that fails the check, merges none of the mod's changes and leaves the mod out for the session (a notice,
  as a refused mod). A mod whose required dependency was left out or skipped there, directly or through others, is skipped and then refused.
  Changes are never undone: when a mod (or a dependency) is refused later, in `Initialize` or its checks, its merged changes stay for the
  session.
- Merged after the translations: a record a mod adds or renames is not translated, not even by its own translation file, and a rename sets
  the shown name only: on a record a translation renamed, the name the engine finds records by (`BaseName`, which it uses for the records it
  finds by a fixed id or name) keeps its earlier value, as when a mod's data file renames a record the core translation renamed. The gear
  blueprints (`<id>.TECH.1`) and wall masters are made after the phase, so they cannot be changed in it; an `<id>.TECH.1` a mod adds is kept
  in place of the blueprint.
- Without any enabled code mod whose entry declares `IModDataPhase`, nothing changes: the data loads as before and mods load in
  `BootSimulation` as described above. With one, every enabled code mod's assemblies load and its entry type is constructed while the data is
  read, before the scene, renderer and population exist (an entry constructor must not need them), including a mod refused later.
  `Initialize` keeps its order and place, each mod checked again against the mods initialized before it, so a dependency that fails to
  initialize refuses its dependents as without a data phase (an optional one that failed is dropped from `Dependency`, though the mod's
  assemblies stay bound to its exports). One difference: of two mods with one id, or two incompatible ones, the later is refused once the
  earlier's code loaded, even if the earlier then fails to initialize.
- `GameDatabase.CodeEdits` holds a fingerprint of each mod's merged changes (the same on every machine and in every language for the same
  changes: rooted paths under the mod's folder, the game install or its Workshop folder normalize to machine-independent tokens and filename
  slashes normalize to `/`; names and the string fields a translation sets ([localisation](formats/localisation.md)) are left out,
  as a mod copies them in the player's language); the navmesh cache key takes them ([simulation](simulation.md#navmesh)) as it stamps the data
  files, so a mod whose changes differ from one start to the next rebuilds the navmesh at every start.
- The game's own runs read the data with the phase; `--no-population` runs it but no `Initialize` (no population is made),
  `--list-starts` runs it before listing the starts, and
  `--data-check`, the launcher and the developer tools read the data files without it.
- Built from the records before `Initialize` (so only the data phase reaches them): the start's place and the scene's objects, the
  renderer's tables, the level data's building swaps, ruins and layouts, the navmesh, the population's towns, factions, relations and
  biome groups, the town buildings, sight and resource rocks, rigs and animations. Made on first use after `Initialize`
  (`PopulationData.Ai`, `Dialogue`, `Combat`, `Items`, `Bodies`, `Surgeons`) or read at each use (squad templates when a squad is made).

## Registration surface

Only where a Harmony patch would break an invariant without an error; everything else is Harmony. A new point is added when a patch
in the wild keeps breaking, not ahead of demand. Mod codes start at `SimulationExtensions.FirstModCode` (1000); a code another mod
holds refuses the second mod. The game holds the codes of BFrizz's Extra Extensions, which it builds in: dialogue conditions 1000-1006 and record
type 1000 (VARIABLE) refuse a mod as taken by `BFrizz_Extra_Extensions` ([dialogue](game/dialogue.md#extra-extensions-conditions)).

- **Tick systems:** `AddSystem(name, factory, anchor)`. `SystemAnchor.Before(part)` goes before the first system of that
  `StandardParts` member, `AfterPart(part)` after its last, `End` after all; a part the world does not build puts the system at the
  end; systems at one place keep registration order. `StandardSystems.Build` builds the standard list first, then splices
  (`Splice`), so the list without mods is the standard one. Captives, beds and attack moves have no anchor of their own. A factory gets
  `SystemBuildContext` (`Data`, the standard systems, `Find<T>()`); one that throws or returns null leaves its system out of that world
  and logs. A phase of a mod's system that throws (a bug, or a game method the mod was built against that has since changed) is caught and
  logged once with the mod id, the system's name and the phase, and the player gets a notice; the system's tick phases (paused orders'
  `Inputs` too) stop from the next serial step, and the fault enters the state hash (`ModSystemFaults`). A throw in a parallel phase lets
  that phase's other partitions finish, so that tick's partial work depends on the thread count, and none of the system's effects of that
  tick are applied. A throw from one of its task handlers, its `RegisterTasks`, its `IChooserOwner.Register` or its `IWorldReady.Ready` stops
  it the same way; its other hooks (observers, filters, the goals and job contributors it registered) keep their own rules. `IStateHashed` puts a
  system's state into `World.StateHash`. A mod system implementing a source interface `World` looks
  up by first match (`IAnimationSource`, `IProjectileSource`...) and placed before the standard one would replace it.
- **Character spawns:** a registered system implementing `ICharacterSpawnObserver` (`Meitou.Simulation.Population`) receives
  `CharacterSpawned(World, in CharacterSpawned)` serially whenever a fresh character finishes spawn assembly in the simulation (towns,
  roaming/campaign/mod platoons, wild/nest squads, captives, player starts, debug spawns, boss/vendor/bar recruit/boss-guard respawns, and
  platoon regenerations; not save loads or unloaded stored squads returning). Runs on the simulation thread in system registration order
  after `World.Characters`, `CharacterCold.Inventory`, `Fighter`, `Appearance`, squad membership, and `World.Uniques` are ready and before
  the character is published to clients. `CharacterSpawned` carries `Character`, `RecordId`, `TemplateId`, `SquadId`, `Faction`, `Site`,
  `Kind` (`CharacterSpawnKind`), `IsUnique`, `IsRespawn`, and `RespawnCount` (for unique characters, persisted in saves: 0 on first spawn,
  1 on first boss respawn, etc.; any unique with `RespawnCount > 0` reports `CharacterSpawnKind.BossRespawn` and `IsRespawn = true`).
  Throwing observers are logged, disabled for that world, and enter the state hash.
- **Weapon grades:** `WeaponGrades` (`Meitou.Simulation.Items`) provides `IsMeitou(ItemInstance)`, `TryResolve(GameDatabase, [manufacturer,]
  model, out WeaponGradeInfo)` (resolving manufacturer/model id or untranslated name to `WeaponGradeInfo(ManufacturerId, ModelId, Level)`),
  `Apply(ItemInstance, in WeaponGradeInfo)`, and `SetGrade(PopulationData, CharacterCold, ItemInstance, in WeaponGradeInfo)` (applying the
  grade and refreshing combat stats, weight, drawn weapon, and replicated appearance via `CharacterRefresh.Refresh`).
- **Resolved combat:** a registered system implementing `ICombatHitObserver` receives `HitResolved(World, in CombatHit)` once per
  landed melee/projectile contact and execution blow on a captive (`CombatSystem.Execute`, `CombatHitSource.Execution`), after its
  ordinary medical, XP, reaction, crime and log work. A fully absorbed contact counts; blocks, dodges, misses and a contact that selects
  no medical part do not. The value payload has delivered damage, armour absorption, selected medical-part index, original
  attacker/victim generations, attack/projectile sequence, approach and pre-hit life/incapacitation flags. Positions are the victim's root, not a measured surface
  collision; pre-damage part health is not supplied. Callbacks run serially in system order, may read the world and change their own
  hashed state, and queue later commands for gameplay changes; they must not mutate world state or call combat recursively. A
  throwing callback is logged (the mod id and the system's registered name) and disabled for that world; others continue. Melee callbacks run in Commit, projectile callbacks in
  `CombatSystem.Schedule` (`ProjectileFlight.Fly`), both before every `SlowWorld` of the tick; execution callbacks run in the captives'
  `SlowWorld`, which has no anchor, so a system draining its own hit queue in `SlowWorld` sees them the same tick only at
  `SystemAnchor.End`, else the next tick. Faulted registrations enter the state hash. Without observers or a hit feed, no payload or event
  queue is made; either way no additional rolls occur (the pre-hit flags are reads).
- **Hit feed:** `AddCombatHitFeed(view)`, for display (blood, gore, hit markers) without racing the tick. Once a frame on the host's thread,
  after the blood and before the frame is drawn (Vulkan and Metal), `view` gets the hits of the ticks since the last frame, oldest first, the
  same payloads observers get; a frame without hits does not call it. With a feed registered the host gives each world a display-only queue
  (`World.CombatHitFeed`, like `BloodMarks`) that the simulation never reads, so it cannot change a run; a new world (load, new game) gets a
  new queue, dropping the old world's hits. A tick may be in flight, so `view` must not touch the world; the list is reused, so copy what you
  keep. A throw is logged with the mod id and that feed gets no more hits for the session.
- **Visual effects:** `PlayEffect(effect, EffectAnchor anchor, seconds = 1, tint = null)` on `ModContext` plays a display-only particle
  burst, e.g. from a hit feed. `effect` is an EFFECT record's string id (its `particle system`) or a Particle Universe system name;
  `HasEffect(effect)` says whether one is loaded now (false before the particles load, while they are off, or off the host's thread), without
  a logged rejection; `DrawnAt(anchor)` where an anchor is drawn now (null when it is not there, invalid, or off the host's thread), so a
  mod keeps an effect only where it shows. `seconds` is how long it emits, in (0, 30], on the particles' frame clock (still while paused,
  faster at higher speeds); `tint` replaces the particles' hue (rgb, 1 the full channel, up to 4), as a race's blood colour does. Anchors
  (`EffectAnchor`):
  - `At(point, turn = null)`: a fixed world point.
  - `Bone(characterId, bone, offset = default, turn = null)`: a bone as last drawn, its position and turn; `offset` and `turn` are in the
    bone's frame, the offset scaled with the character.
  - `Weapon(characterId)`: the melee weapon the character holds drawn (the gear blood's blade, docs/game/blood-decals.md "On weapons and
    gear"): origin at the weapon mesh's hilt end, +Y along the blade, X across its width, stretch = weapon length / 8.5.
    `Weapon(characterId, offset, turn = null)` moves and turns that frame, the offset in its units times the stretch (`(0, 6, 0)` is 6/8.5
    of the way to the tip on any weapon; `Scaled` / `Sized` leave the place alone; not yet checked in the game). `.OnBlade(n)` (n in
    [0, 3]) takes the character's held blade n instead: 0 the one at the `hands` point, then the held blades a mod's look draws at other
    points (a second blade in the other hand), in the look's part order; not there while no such blade is drawn.
  - `Building(id, offset = default, turn = null)`: a player-built or nest building of the snapshot (`WorldSnapshot.Buildings`,
    `NestBuildings`, by `BuildingSnapshot.Id`), its origin and turn. Town buildings of the level data and furniture are not covered (no
    host-side lookup by id); worn items are skinned to the skeleton and have no frame of their own: use a `Bone` (e.g. `Bip01 Spine2`).
  - `Projectile(id, offset = default, turn = null)`: a bolt (`ProjectileSnapshot.Id`, from the projectile feed below) where it is drawn,
    in flight or stuck in the ground: origin at its nose, +Y along its flight. Gone once the bolt leaves the snapshot.
  - `.Scaled(stretch)` on any anchor overrides its stretch, in (0, 100]; `.Sized(factor)` multiplies the stretch (the anchor's own, a
    blade's, or `Scaled`'s), in (0, 100], so an effect grows with a level while keeping the blade fit; `.Pulsing(amount, seconds)` swings
    that size by `amount` in [0, 1) either way once every `seconds` in [0.05, 60], from the effect's start.
  - `.AtFullResolution()` on any anchor keeps its particles out of the low-resolution particle targets (`EffectUnit.FullResolution`: the
    particles skip `ParticleRenderer`'s divisor choice), so a large burst stays sharp at the cost of its full-size fill. Shared particle code,
    so both backends; Metal untested. The flag is part of the anchor a kept effect or trail is keyed by, as `Lit()` is: renew or stop it on
    the same anchor. **Verified** by `ModVfxHooksTests` (the anchor flag); not seen drawn in the game.
  - `.LitTranslucent()` is `.Lit()` for a medium the light goes through (thrown water, `EffectUnit.Translucent`): a shadow over its
    particles keeps most of the sun on them and they take the light's brightness but not its hue ([render-post](render-post.md) "Lit
    dust"), so spray beside the body that shades it does not go near black as `.Lit()` dust does, nor sandy under a low sun. Part of the anchor's key as `Lit()` is.
  The system's origin is at the anchor, its axes turned to the anchor's frame; the stretch is a uniform system scale, as Particle Universe's
  (`ParticleSimulation.Stretch`: it multiplies the system's `scale` and `scale_velocity`, so every place, shape, particle size, speed and
  affector reach, and the technique's position; 1 changes nothing). A blade system authored along its +Y with its origin at the
  weapon's base (the original Elemental Enchantment mod's convention, **Observed** from its shipped `.pu` files: a box from y 1.5 to 8.5)
  thus covers about 18% of the weapon to the tip; a base-game system authored at its origin plays at the hilt end. The effect follows its
  anchor each frame (`ParticleRenderer.MoveBurst`); on a `Bone` or `Weapon` its particles stay in the anchor's frame, moving and turning
  with it (as every technique's `keep_local`, turned too: `ParticleSimulation.KeepLocal`), while point and building effects throw theirs into
  the world; while the anchor cannot be located (character not drawn, weapon sheathed, building
  gone, unknown bone) it pauses (its emission stops) and starts again where the anchor is, for the seconds left. `PlayEffect(effect, point,
  ...)` and `PlayEffect(effect, characterId, bone = null, ...)` are `At` and `Bone` (null: `Bip01 Spine2`). Each `PlayEffect` is a new
  burst; `KeepEffect(effect, anchor, seconds, tint = null)` is the mod's one for that effect and anchor (its scale, `Scaled` / `Sized` /
  `Pulsing`, aside): called again before it ends it is renewed to `seconds` from then, not restarted, taking the new scale in place (another
  tint restarts it), so a mod keeps an aura up by re-calling within 30 s and makes it flare after a hit by re-calling with a larger size;
  `StopEffect(effect, anchor)` ends it (its particles live out). Requests queue and start at the next frame, after the hit feed, through the
  renderer's own bursts (`ParticleRenderer.Burst`, as the blood and dust do): at most 16 started a frame, 64 alive (playing or paused) and
  128 waiting. A bad request (unknown id; anchor kind, point, offset or turn not usable; no character or bone; no building id; a negative
  bolt id; stretch, size, pulse, lifetime or tint out of range; full queue; a call off the host's thread) returns false and is dropped,
  logged once per mod and reason.
  Call it only on the host's thread (host-side callbacks: hit feed, UI, key actions, debug rows), never from a tick system. The simulation
  never reads it, so the state hash is untouched; without code mods the frame skips it; a new world drops all effects, and a mod that fails
  its `Initialize` loses its own. **Verified** by `ModVisualEffectsTests` (order, tint, lifetime, caps, rejection logging, a dropped mod's
  effects; each anchor kind's frame; pause and resume; keep, renew and stop; the old overloads; kept-local particles following the burst; the
  stretch scaling places, sizes and speeds) against a recording sink and frame source. The bolt anchor, `Sized`, `Pulsing` and the renewal in
  place are **Observed** by a scratch program against a recording sink (2026-11-23), not in the game.
- **Trails:** `KeepTrail(EffectAnchor anchor, TrailStyle style, seconds)` on `ModContext` keeps a display-only ribbon trail (as Ogre's
  `RibbonTrail`) on any anchor above, sampled each frame where the anchor is drawn. `TrailStyle`: `Span` 0 (default) is a ribbon through the
  anchor's point facing the camera, `Width` (default 2) wide at the head and `EndWidth` (null: the same) at the tail; `Span` above 0 is a
  band swept by the anchor's +Y from its origin that far times its stretch (on `Weapon`, 8.5 reaches the tip: a blade trail); `Seconds`
  (default 0.3, up to 5) is how long a place stays; `Colour` (rgb up to 4, alpha 0 to 1) at the head fades to `EndColour` (null: the same,
  alpha 0) at the tail; `Material` names a particle material (an Ogre `.material` of the particles, base game or a mod's) for its texture,
  blend and colour, null for Meitou's soft additive streak. The texture's v runs across the trail and u along it (0 head, 1 tail, one value
  per piece); a name the particles do not have draws Meitou's streak. `seconds` (up to 30) is how long it keeps taking places; renewed by
  the same mod and anchor (scale aside) it takes the new style and scale in place; `StopTrail(anchor)` stops it taking places (what it drew
  fades out). While the anchor is not drawn the trail takes nothing and starts a new run when it is back (no piece across the gap). At most
  64 trails at once and 64 places each; drawn after the bolt tracers in the particles' pass (`ParticleRenderer.Ribbons`, a quad on its own
  axes per piece), depth tested, unlit, on both backends. Host thread only, validated and logged once per
  mod and reason (anchor problems as `PlayEffect`'s, a style out of range, lifetime, more than 64, off the host's thread); the simulation
  never reads it; a new world drops all trails, a mod that fails its `Initialize` loses its own; nothing runs without code mods. Engine API,
  not in the original. **Observed** by a scratch program against a stand-in frame source (pieces per sample, band span, fade, gaps, stop,
  caps, rejection logging; the drawn quad's size and facing), not in the game. `CharacterSnapshot.Attacking` (a melee swing of its own in
  progress, the combat system's attack technique playing, from the published tick) lets a mod keep a blade trail only while swinging, e.g.
  `KeepTrail(EffectAnchor.Weapon(id, new(0, 7, 0)), style, 0.2f)` renewed each frame it is set (not yet checked in the game).
- <a id="terrain-decals"></a>**Terrain decals:** `AddTerrainDecal(type, position, direction, size, abgrColour, lifeSeconds = 99)` on `ModContext`
  lays a decal on the ground as the blood marks are: one of the blood's textures of that `TerrainDecalType` (a variant picked by a seeded
  random), turned to `direction` on the ground (zero: +Z), `size` units across in [0.05, 200], in packed ABGR, fading out over
  `lifeSeconds` of game time in [0.5, 600]. Any thread; at most 64 queued between two frames, handed to the blood's `TerrainDecalStore` once a
  frame (`GameMods.UpdateModDecals`). Returns false, queuing nothing, for a value that is not finite or out of range or a full queue. They go
  into the store with the blood's, so they age, stack and are drawn as blood is, and a save writes them into its TERRAIN_DECALS record with the
  blood's. With the Blood setting off there is no store and the queue is dropped each frame; a new world drops what is queued. Never read by
  the simulation. Both backends (the store is shared); Metal untested. **Verified** by `ModVfxHooksTests` (rejection, the cap, the drain);
  not seen drawn in the game.
- <a id="tracers"></a>**Tracers:** `AddTracer(head, tail, width, colour)` on `ModContext` draws one streak for the next frame as the bolts'
  tracers are drawn (`ParticleRenderer.Tracers`: after the effects, alpha blended, unlit, at full size; `colour` rgba at the head fading to
  nothing at the tail), `width` in [0.005, 20] units. Any thread; at most 256 queued between two frames, added after the bolts' tracers each
  frame, so a mod calls it every frame it wants the streak. Returns false for a value that is not finite or out of range or a full queue;
  without the particles the queue is dropped; a new world drops what is queued. Both backends (shared particle code); Metal untested.
  **Verified** by `ModVfxHooksTests` (rejection, the cap, the drain); not seen drawn in the game.
- **Projectile feed:** `AddProjectileFeed(view)` on `ModContext`: once a frame on the host's thread, `view` gets the bolts' changes
  between the shown snapshots (`ProjectileEvent`: id, `ProjectileChange` `Fired` / `Landed` / `Gone`, shooter, position, direction, speed,
  `live ammo` mesh), in the snapshot's order, then the gone ones by id; a bolt first seen stuck is `Fired` then `Landed`; `Gone` covers a
  bolt that struck a body (the hit feed has the hit), ran out or was cleared, with its last seen place. Read from the published snapshot, so
  the simulation never sees it and nothing is hashed; frames that show the same snapshot get nothing, and a bolt shot and gone between two
  shown snapshots is never told. A new world (load, new game) is taken as it is, telling nothing of its bolts already there. The list is
  reused: copy what you keep. A throw is logged with the mod id and that feed gets no more. Without a feed the host does not compare
  snapshots. Engine API, not in the original; **Observed** by a scratch program over hand-made snapshot lists.
- <a id="building-event-feed"></a>**Building event feed:** `AddBuildingEventFeed(view)` on `ModContext`: once a frame on the host's thread, when
  the visible building revision changes, `view` gets the changes of `WorldSnapshot.Buildings` since the last look
  (`BuildingLifecycleEvent`: id, record, name, position, `BuildingLifecycleEventKind`): `Placed` for a new id, then for a known one
  `Destroyed`, `Repaired` (no longer destroyed: a builder's first touch makes it a ruin to rebuild) or `Completed`, the first that applies,
  in the snapshot's order, then `Removed` for each id gone.
  On multiplayer clients the feed covers [streamed sites](replication.md#zone-chunks-and-overlays). Entering or leaving coverage is silent
  (**Observed** in `ModBuildingEvents`).
  Nests and the level's town buildings are not in that list and are not told. A new world (load, new game) is taken as it is, telling nothing.
  Subscribers run in load order; the list is reused, so copy what you keep; a throw is logged with the mod id and that feed gets no more.
  Read from the published snapshot, never by the simulation. Engine API, not in the original. **Verified** by `ModEnvironmentAndBuildingTests`
  (the quiet seed, each kind, a throwing feed) over hand-made snapshot lists; not run in the game.
- **Glow:** `Glow(GlowTarget target, colour, seconds, strength = 1)` on `ModContext` makes a target give off light of its own (display
  only). Targets (`GlowTarget`): `Character(characterId)`, the whole drawn character (body, worn items, what it holds); `Weapon(characterId)`,
  the blade of the melee weapon it holds drawn (from 0.3 of the weapon mesh to the tip, the gear blood's mapping, docs/game/blood-decals.md
  "On weapons and gear"; never sheathed, worn, scabbard or ranged parts); `Worn(characterId, slot)`, its parts in one `AttachSlot` (the
  game's `ATTACH_*`: `Hat`, `Body`, `Legs`, `Boots`, ...). On a part several of a character's targets cover, the weapon's or the slot's wins
  over the whole character's. Buildings are not a target: the building renderer's instances carry their own data in the w of their rows and
  have no room set aside for a tint. `colour` is rgb (1 the full channel, up to 4), `seconds` in (0, 30] on the game clock, `strength` in
  [0, 4] (the level drawn is the brightest channel times it, in eighths, at most 15.9; 0 shows nothing). One glow a target: a newer request
  replaces it, fading from where the old one stood, so re-calling it before it ends keeps it up with no restart; each fades in and out over
  0.25 s; `StopGlow(target)` fades out early the one this mod set (false: none). The renderer adds it to the lit colour before fog, brighter
  at the silhouette, so bloom picks it up; it rides in bits 16-23 of the w of the instance matrix's four rows (the blood keeps the low 16
  bits; instance flag bit 31), the blade mask in the level byte's bit 7. Particles are separate: a burning blade is `Glow(GlowTarget.Weapon(id),
  ...)` and `KeepEffect(effect, EffectAnchor.Weapon(id), ...)`. Requests are validated and logged once per mod and reason (no character or
  an unknown kind, colour, lifetime or strength out of range, more than 256 targets, off the host's thread); host thread only; never read by
  the simulation; drawn in the world only, never in the squad portraits; a new world clears all glows, a mod that fails its `Initialize`
  loses its own. **Verified** by `ModGlowsTests` (fade, replace, stop, expiry, rejection logging, drop, clear; which parts each target
  lights; the packing).
- **Tint:** `Tint(GlowTarget target, colour, seconds, amount = 1, throughWalls = false)` on `ModContext` blends the target's own surface colour
  (its albedo) towards `colour` (each channel 0 to 1) by `amount` (0 to 1) before it is lit, as the original Vital Sense's `coloroverride`
  (**Observed** from its shipped shaders). It shares the glow's store: one glow or tint a target, each replacing the other, the same fade,
  lifetime, caps, `StopGlow` and rules. Packed in the same bytes: a tint's colour bytes stay at most 254 (a glow's brightest channel is
  always 255), its share in the level byte's low 7 bits, the blade mask as for a glow. `throughWalls` (a whole-character target only, at
  most 64 characters) also draws the character, tinted, where the scene hides it (the original's `overrideDepth`, which drew the skin at
  depth 0): it is drawn alone into a mask as the hover outline's characters are (`CharacterRenderer.DrawHoverMasks`), and where the
  scene's depth is nearer, the mask's colour half-blended towards the tint at the tint's share is laid over the finished picture; no outline,
  nothing where it is seen. One mask per tint colour, at most 8 colours a frame (later ones are left out); Vulkan only. Rejected (logged
  once): a colour or amount above 1, through walls on another target or past 64 characters. **Observed**: the packing, validation and
  shader compilation by a scratch program; not seen drawn in the game.
- Drawing **Observed** in `--duel` through forced glows and effects, not a mod's call: `Character` lit one duellist whole in cyan (body and
  armour; at strength 1 it washes out the texture) while `Weapon` lit only the other's drawn katana blade, its hilt and back scabbard not;
  `kenshi_fire1_small` kept on `Bone(..., "Bip01 Head")` and on `Weapon` burned over the heads and at the hands, following both duellists.
  The original Elemental Enchantment's `SB_Prototype_Fire` kept on both duellists' `Weapon` (a katana: weapon length 21.15 world units,
  stretch 2.49) burned along each blade from near the hilt to the tip and stayed on it mid-swing; its `SB_Prototype_IceBlade` showed a
  faint cyan mist along a blade. Not seen: a `Worn` target, a `Building` anchor (no player or nest building in the duel).
- **Post passes:** `AddPostPass(new PostPass(name, fragment) { Stage, Order, Prepare })` (`PostPass.cs`) adds a full-screen pass to the frame's
  post chain; the game compiles it when it first runs, makes its pictures, binds its inputs and times it, so a mod patches nothing in
  `PostProcess`. `Stage`: `PostStage.Scene` is the scene in linear HDR at the display size, after the upscaler and the depth of field and
  before the exposure's measure, the bloom and the tone map; `PostStage.Picture` (the default) the finished picture after the tone map, grade,
  anti-aliasing and heat haze, before the interface (0..1, above 1 in HDR output: `PostPassFrame.Hdr`). Passes of a stage run by `Order`, then
  registration, each reading the one before; at most `PostPass.MaxPerMod` (32) a mod. `fragment` is whole GLSL as the game's post shaders:
  `#version 330 core`, `in vec2 vUv;` (0..1 over the picture), one `out vec4`. Declared by these names the game binds `uniform sampler2D
  uImage` (the picture so far, linear, clamped), `uniform sampler2D uDepth` (the scene's depth at the render size, nearest; read through
  `PostPass.DepthGlsl`: `depthIsSky`, `depthViewZ(d, uPlanes)`, as the convention differs per backend) and `uniform sampler2D uNormal` (the
  lit surfaces' normals, read through `PostPass.NormalGlsl`'s `meitouNormal(uv)`: world space, zero where none: the sky and
  foliage cards; Vulkan. While a pass that declares it is on, from the frame after it first ran, the scene keeps its surface target and
  every lit fragment stores its normal there (`uGiParams.z` bit 32), whether or not the indirect light's resolve or the reflections are on,
  and the chain copies the normals out each frame before later passes reuse that target's memory, into two 16-bit channels at the render
  size, 4 bytes a pixel: `PostProcess.CopySurfaceNormals`),
  and sets `uniform vec2 uViewport` (pixels), `uniform vec2 uPlanes` (near, far) and
  `uniform float uTime` (seconds, wrapped hourly). `Prepare(PostPassFrame)` runs on the render thread each frame the pass is on, before the
  stage draws: it sets the pass's own uniforms by name (`Set`: float, int, vec2 to vec4, mat4; an unused name is ignored), binds mod-owned
  2D textures (`Bind(sampler, PostTexture?)`: `PostTexture(width, height, format, filter)` with `PostTextureFormat.Rgba8` or `R8`,
  `PostTextureFilter.Linear` or `Nearest`, up to `PostTexture.MaxSize` = 2048 per side; `SetPixels` is thread-safe and uploads lazily only
  when changed; unused textures are evicted after a few frames; `uImage`, `uDepth`, `uNormal` and unused samplers are ignored, and `null`
  or omitting a previously bound sampler resets it to the stand-in), reads the picture's size, the scene camera (`FieldOfView`, `Aspect`,
  `Near`, `Far`, `View`, `Eye`), `Seconds`, `HasScene`, `HasNormals`, `Hdr`, `TopDown` (Metal: `vUv.y` 0 is the top row), and may set `Skip`
  to leave the frame out. `PostPass.Enabled` turns a pass on and off at any time, from any thread.
  With no pass on in a stage the chain draws as without mods: no picture is made, no pass added. A fragment that does not compile, or a
  `Prepare` that throws, turns the pass off for the session (`PostPass.Fault`, one log line with the compiler's message). Not run in a tile of
  a tiled screenshot (a pass works on the whole view). Both backends (`PostPassRunner`, called by `PostProcess` and `PostComposite`); Metal has
  no normals and takes no GPU time for a pass, and is untested. **Verified** by `ModPostPassTests` (a Vulkan device, validation and
  synchronization validation on): a scene pass, then two picture passes in order with a uniform from `Prepare`, the depth and the
  stand-in normals, with and without TAA and FXAA; a broken fragment and a throwing `Prepare` turned off; every pass off draws the plain chain.
  **Observed** in the game (2026-11-27, Windows, Vulkan, a scratch mod in a new game, offscreen): a scene pass tinting the picture before the
  tone map, a picture pass drawing depth outlines and the surfaces' normals under the interface, the normals also with the indirect light
  and the reflections off, and with the sun shadows off as well (the lean lighting programs).
- <a id="pose-modifiers"></a>**Pose modifiers:** `AddPoseModifier(IPoseModifier)` on `ModContext` lets a mod change how characters are drawn
  posed (cloth, hair, an active ragdoll), never the simulation. Modifiers run by `Priority` (default 0), lowest first, equal priorities in load
  and registration order, each given what the one before left. `NeedsRepose(key)` (host thread, while the renderer picks the characters to
  pose this frame) keeps an unfrozen character posing every frame, on screen or off, while any modifier answers true.
  `AdjustPose(context, pose)` changes the animated pose itself: `PosedSkeleton` reads any bone in model space (+X left, +Y up, +Z forward)
  and `Turn`, `Move` and `LeanAtLeast` change it with its whole subtree, before the IK, the skinning, the attachments and the gear sway. The
  IK only fits the legs to the ground under them and keeps what was asked, so moving the pelvis down sinks the feet: bend the legs to crouch.
  A number that is not finite throws. A mod whose own state changes the pose answers `NeedsRepose(key, character)`, so a paused or distant
  character is posed again. Display only: hits and reach follow the unchanged simulation pose. Name a condition from the context:
  `Animations` (each with its weight; scale by it to fade with the animation), `WeaponDrawn`, `IsRagdoll`, and `Character` for what the mod's
  systems know of the character (null for a preview). Portrait cells posed still from the idle stance are not posed through the modifiers.
  A `LeanAtLeast` costs about 0.25 µs (**Observed**, the base game's `male_skeleton`, Release). Sharing: each modifier sees what the ones before left. `Turn` and `Move` add up, so
  two mods answering the same condition stack; `LeanAtLeast` only makes up what is missing, so for one direction the largest request holds
  whatever the order (at weight 1). Use it for clearance, such as arms held out from bulky armour.
  `ResolveBonePose(context, current)` runs before the skinning and may return another `BonePose` (null: the animation's own), which the
  attachments, the gear sway and Big Head Mode then follow. `ModifyPalette(context, palette)` runs after the
  skinning and the sway, before the upload, on the palette's bone matrices: the rig's bones (`context.Rig.BoneCount`), and for a person
  wearing a skinned backpack (rig of up to 128 bones, `CharacterAsset.SwayPalette`) a second copy after them, turned by the pack's swing,
  that the pack's hanging vertices are skinned to; so its length is the rig's bone count or twice it. Both run on the pose workers, in
  parallel across characters, so they must be thread-safe. `PoseModifierContext`: the character's draw key, rig, world matrix, scale, `IsInterior`, `IsPortrait`
  (posed for a portrait only, not drawn in the world), `Snap` (a first pose or a snap: no blend from the last) and the renderer's motion clock. A throw is logged
  with the mod id and turns that modifier off. The game's world renderer gets them on both backends (`CharacterRenderer.PoseModifiers`, set
  at boot and when the mods load); tools' renderers (icons, the crowd harness) do not. Metal untested. **Verified** by
  `ModPoseModifierTests` (order, `NeedsRepose`, the chained pose and palette, a throwing modifier, a subtree turned, leans that do not
  stack). **Observed** in the game (Windows, Vulkan, offscreen): a scratch mod's `LeanAtLeast` held armoured characters' hanging arms out.
- <a id="camera-modifiers"></a>**Camera modifiers:** `AddCameraModifier(ICameraModifier)` on `ModContext` moves the drawn camera once a frame
  on the host's thread, after the rig, the free camera or the cinema placed it and before photo mode and the draw (never over the title, nor
  in photo mode, which owns the lens). Modifiers run by `Priority` (default 0), lowest first, equal ones in load and registration order;
  one that sets `context.Exclusive` takes the camera for the frame and the later ones are not called (a kill-cam at a low priority, a shake
  at a high one). `CameraModifierContext`: the `Camera` (`WorldCamera`: target, yaw, pitch, distance, roll, eye, set directly), `DeltaTime`
  (real seconds), `IsFreeCamera`, `IsCinemaActive` (the cinema holds, plays, records or has its editor open, or a squad tour/flight), `IsPhotoModeActive`; `FieldOfViewOverride` (radians, applied when in (0.05, 3); the camera's own comes back the first frame none
  asks, unless the free camera or the cinema holds the camera), `FocusDistance` and `Aperture` (start at the camera's; what is left stays on
  the camera until changed, null gives them back to the automatic focus and the look's aperture) and `CinematicView` (starts at the game's:
  on in the free camera and the cinema's cameras; on asks for the camera effects, [render-post](render-post.md#camera-effects-order), and
  takes the near tree fade away). `OnPhotoModeChanged(active)` tells each modifier when photo mode opens and when it ends (left, or
  abandoned at a load). A throw is logged with the mod id and turns that modifier off. Both backends (`GameLoop.MoveCamera`,
  `MetalGameLoop.FollowWithCamera`) and `--no-gpu` (`HeadlessGameLoop.MoveCamera`, not on a server nobody plays on); both Vulkan and Metal apply `PostOptions.CinematicView` for camera effects and near tree fade. Engine API, not in the original. **Verified** by `ModCameraModifierTests` (order and `Exclusive`, the lens restored, photo
  mode, a throwing modifier); not seen in the game.
- **Graphics overrides:** `context.Graphics` (`ModGraphics`) lays a mod's values over the player's look settings for as long as the mod
  holds them, without changing what the player set: `Override(setting, value)` (clamped to the setting's range, a switch on from 0.5),
  `Release(setting)`, `ReleaseAll()`, `Get(setting)` (the player's value, whatever is laid over it) and `Settings`, the keys: those of
  `meitou.user.json`'s `graphics` and of the look presets, a slider's label or `Meitou: ` and a switch's. The settings are the post chain's
  look (`GraphicsOverrides`): `Exposure` (0.05 to 4), the sliders of tone map, grading, heat haze, bloom, vignette, film grain, depth of field aperture, night
  grading and adaptive exposure, and the Letterbox aspect, and the switches `Bloom`, `Depth of field`, `Vignette`, `Film grain`,
  `Letterbox`, `Camera effects in the strategy camera`, `Tone map and grade`, `Night grading` and `Adaptive exposure`. The overrides are in the options only while the world is drawn (`WorldFrameRunner.DrawWorld`
  lays them on before and puts the player's values back after), so the settings menu shows the player's values, a change made there stays,
  and nothing of a mod's reaches `meitou.user.json` or a preset. Of two mods overriding one setting the one that set its override last wins;
  a mod that fails in `Initialize` or in a frame callback loses its own. An override lasts until released, across a load. Call on the host's thread. Both
  backends (the options are shared). **Verified** by `GraphicsOverridesTests` (laid on and taken back, the player's value read meanwhile,
  the clamp, the order of two mods, release and drop). **Observed** in the game (2026-11-27, Windows, Vulkan, a scratch mod, offscreen): the vignette and
  the grain at 1 drawn over a new game while `Get` read the player's off and 0.35 and the settings file held nothing of it.
- **Lighting hooks:** `"lighting": { "file": "toon.glsl", "params": { "strength": 1.0 }, "textures": { "ramp": "ramp.png" } }` in
  `meitou.json` (`CodeModLighting`) puts a mod's
  GLSL into `kenshiLight`, the one function every lit surface goes through (terrain, buildings, characters, foliage, grass, debris,
  impostors; `AtmosphereShaders.Functions`), with no Harmony patch on the shader compiler. The file defines any of
  `vec3 hookAlbedo(vec3 albedo)` (the surface colour before it is lit),
  `vec3 hookLight(vec3 light, vec3 sun, vec3 sky, vec3 n, vec3 v)` (`light`: what the albedo is multiplied by, the diffuse light of the
  sun, the sky or the probes and the lamps; `sun`: the sun as it reaches the point, shadowed, on a surface facing it; `sky`: the light with
  no sun in it, the sky's or the probes' and the lamps', so `light` never exceeds `sun + sky`; `n` the shading normal, `v` towards the eye;
  with [linear lighting](render-lights.md#linear-lighting) on, the lamps are in neither and are added after the hooks)
  and `vec3 hookLit(vec3 lit, vec3 albedo, vec3 n, vec3 v, vec3 world)` (the lit colour with its speculars, before the haze). It also
  reads `hookSunDirection` (towards the sun), `hookSunColour`, `hookWorld` (the lit point) and `hookSeconds` (the game clock, wrapping at
  4096), set before the hooks run. Hooks of several mods run in load order, each behind its own switch. A parameter is read in the GLSL as
  `PARAM_name` and set while the game runs: `context.Lighting` (`LightingHook`, null without an installed hook) has `Enabled`,
  `Set(name, value)`, `Get(name)` and `Params`, from any thread, drawn from the next frame with no recompile. The switches and parameters
  are one frame-global array (`uModLight[32]`: 128 numbers for every mod, one switch and at most 31 parameters each;
  `FrameConstants.ModLight` in the native model, both backends). A texture is read in the GLSL as `TEXTURE_name`, a `sampler2D`
  (`texture(TEXTURE_ramp, uv)`): `textures` names each image in the mod's folder, as its file (`"ramp": "ramp.png"`: the edge pixels go on
  past the image) or as `{ "file": "noise.png", "repeat": true }` (it tiles); PNG, TGA, JPG or the top level of a DDS, kept as RGBA 8 bits a
  channel as the file holds them (no colour conversion), with mip levels made from it, loaded once at the start. The hooks hold 4
  textures together (`uModTexture0` to `3`, `LightingHookTextures`): frame globals, read through the bindless table by a native program
  and as a sampler of its own by a legacy one (each is then one of the 16 direct samplers a Metal fragment stage has). A hook past the
  fourth texture is left out; an image that cannot be loaded is logged and reads black. The hook is off until the mod's `Initialize` starts (so not over the
  title) and off again when it throws; with every hook off the hooks' part of the shader is skipped whole.
  The files are read from the manifests at the game's start (`GameMods.InstallLightingHooks`), before any lit program is compiled, because
  the lighting text is made once: a file changed later takes effect at the next start (**Observed**, 2026-11-27: a tint changed in the file
  while a hidden session ran kept its colour until the game was started again). Every name a file declares at file scope (function,
  constant, struct, macro) gets a name of its own in the shaders (`LightingHookFile`: `meitouHook<n>_<name>`, every use renamed with it), so
  a helper may have any name and two mods may share one. A file is left out, with a log line, when it holds `#version`, `#extension`,
  `#include` or `#pragma`; `uniform`, `in`, `out` or `layout` at file scope (no input of its own beside the declared textures); `discard`, a
  derivative or `gl_Frag*` (the grass lights its vertices); a declared name that reads as a swizzle (`xy`, `rgb`) or starts with `gl_`,
  `meitou`, `PARAM_` or `TEXTURE_`; a declaration the check cannot read (the name must follow its type); or when the hooks so far plus this one do not compile
  together in a scratch vertex and fragment stage. It sees its own names, its `PARAM_`s and `TEXTURE_`s and the four inputs above, not the game's functions
  or uniforms. Without an installed hook the lighting text is the game's own, character for character.
  What later passes add follows the hooks (`LightingHooks.BeforeReturn`): the traced sun's term is written as the hooked colour with the sun
  less the hooked colour without it, so it is exact where a ray's mask is 0 or 1 and a straight line across a penumbra; the albedo the lit
  fragments store for the indirect light's resolve, the reflections and the lamps' traced shadows is the hooked albedo times the gain the
  hooks gave the light and the lit colour (clamped to 1), so those passes add and take back hooked light to the first order: a `hookLight`
  that bands the light keeps the bands it made from the sky's ambient, and the probes' share changes them smoothly. `file`: a path inside the
  mod's folder, at most 128 KiB; `params`: names of letters, digits and `_` (at most 32 characters) with the number each starts at. An older
  game ignores the key.
  **Verified** by `LightingHookTests`: the manifest's textures, their samplers in order and the refusal past the fourth; the file checks
  and the renaming; two hooks with the same helper name installed and compiled
  together, a broken one and one calling a game function refused, none taken once the text is made; the lighting text with the hooks in
  compiles as a lit vertex stage and a lit fragment stage, and without a hook is the same text. `NativeShaderTests` checks the frame
  block's layout with `modLight`.
  **Observed** in the game (2026-11-27, Windows, Vulkan, a scratch mod in a new game, offscreen): the hook installed at the start, every
  program compiled; `hookLight` banding the ground's light by day with the cascades and with the traced sun, traced lamp shadows and
  reflections on (the two pictures differ as the game's own two do, at the shadows' edges), the lamps' light kept at night; `hookAlbedo`
  saturating and `hookLit` tinting every lit surface, each by its parameter; a clamped ramp image and a tiling hatch image read by
  `hookLight` on the terrain, the buildings and the foliage; switched off, the picture is the same as without the mod, pixel for pixel.
- **Character surface hooks:** `"characterSurface": { "file": "wounds.glsl" }` in `meitou.json` (`CodeModCharacterSurface`) puts a mod's GLSL
  into the characters' colour program (`CharacterShaders.FragmentBody`, `CharacterSurfaceHooks`), with no Harmony patch on the shader text or
  the draw code. The file defines `void hookSurface(inout vec3 albedo, inout float gloss, inout float metal, inout float alpha, vec2 uv, vec4
  meshColour, vec3 bind)`: the part's surface once its material, the blood and the wounds are laid and before it is lit (`albedo`, `gloss`,
  `metal`; on a body a gloss above 0.5 is then softened towards 0.5 as the original does, dry too, an item keeps it), `uv` the mesh's, `meshColour` the mesh's own vertex colour as the file holds it (`vMeshColour`, in every view, which the colour
  program's `vColour` is not), `bind` the vertex as modelled. It runs only on the parts the mod marks:
  `context.CharacterSurface` (`CharacterSurface`, null without an installed hook) has `Mark(Func<CharacterSurfaceAsk, bool> applies,
  bool overlay = false)`, asked when a part's material is made (a look built or rebuilt; `CharacterSurfaceAsk`: the look, the part and its mesh's
  path), the first mark of every mod's in registration order that accepts the part winning. A marked part's material record carries the hook's
  number (`vestCount` bits 8 to 15). With `overlay` the part is an overlay, a mesh laid over another (a bruise over the skin): the main view
  draws it in its blended see-through pass alone (`DrawSeeThrough`), over what lies under it by the hook's `alpha` (0 discards), whichever
  way the characters are drawn (the colour pass or the visibility buffer); the colour pass, the depth prepass, the visibility buffer's id pass,
  the motion pass and the shadow casters leave it out (`vestCount` bit 16), and so do a portrait and an icon, which have no blended pass. A
  part that is not an overlay keeps an `alpha` of 1. The file is checked as a lighting hook's is (no `#version`, `uniform`, `in`, `out`,
  `discard`, derivatives; its file-scope names renamed `meitouSurface<n>_<name>`) and compiled with the others in a scratch program; one that
  fails is left out with a log line, as are hooks past the 32nd. The files are read at the game's start
  (`GameMods.InstallCharacterSurfaceHooks`), before any character program is compiled. Without an installed hook the character programs
  are the game's own, but for the overlay bit the depth programs test, which no material carries then. An older game ignores the key.
  A hook reads `vec4 meitouCharacterValue`: the four numbers the mod gave the wearer's slot with
  `CharacterSurface.SetValue(character, slot, value)` (zero where none, on portraits and icons too unless set), for surfaces that differ from
  one character to the next, such as dirt up to a water line at a height of `bind`. It may be set every frame, builds no look and is not saved;
  a new world drops every value. A part carries it in the w of its last-frame matrix rows, which the motion vectors do not read.
  A hook may also write `vec3 meitouCharacterEmissive` (`#define MEITOU_CHARACTER_EMISSIVE 1`, reset to zero before each call): HDR self-lit
  colour added after lighting and before fog (not on icons), for glowing visors, lenses or overlays.
  Engine API, not in the original.
  **Verified** by `CharacterSurfaceHookTests`: the manifest key and its refusals; the file checks and the renaming; two hooks with the same
  helper name installed and compiled together, a broken one left out, none taken once the text is made; no hook code without a hook.
  **Observed** in the game (2026-11-29, Windows, Vulkan, the Brutality mod's wounds in a sandbox fight): its bruise, scar and blood-run
  overlays marked as overlays and drawn by the hook as thin feathered streaks over the skin and the clothing, with the colour pass and with the
  visibility buffer (`MEITOU_CHARACTER_VISIBILITY=1`), no slab of solid triangles and no shader error.
- **Hits before they land:** a registered system implementing `ICombatHitFilter` receives `HitLanding(World, ref PendingHit)` for each melee
  blow about to hit (after the defender's block and dodge are decided), bolt about to strike a body and execution blow on a captive, before
  armour and toughness: the tick, the `CombatHitSource`, attacker and victim, the sequence and blow as in `CombatHit`, whether the victim
  was the chosen target, and the `DamagePacket` as it leaves the weapon (cut, blunt, pierce, stun, bleed multiplier, armour penetration).
  The filter may change `Packet` (a changed value finite and, but for armour penetration, not negative) or set `Cancelled`; nothing else it
  changes is taken back. A cancelled melee blow is a miss in every respect, a cancelled bolt flies on past the victim as past a friend, and
  a cancelled execution blow does no damage: the captive jobs that strike it keep striking, and the kill job's scream still plays, until one
  lands. A melee blow's "hit dealt" experience follows the filtered packet. Filters run in system order, each seeing the hit as the earlier
  ones left it, until one cancels. They run serially where the hit lands (melee in Commit, bolts in `CombatSystem.Schedule`, executions in
  the captives' `SlowWorld`), may read the world and change their own hashed state, must not change characters or other world state or call
  combat, and must answer from the world and the hit alone. The one-punch debug cheat ignores the packet but keeps a cancel. Hits on doors
  and walls are not filtered. A filter that throws or breaks the packet's rule is undone for that hit, logged and disabled for that world;
  faulted registrations enter the state hash. Without a filter no payload is made.
- **Hit reactions:** a registered system implementing `IBlowReactionFilter` (`Meitou.Simulation.Combat`) is asked `Reaction(World, in
  BlowReactionAsk)` for each melee blow and bolt that lands on a victim it leaves on its feet (a downed victim is not asked): the tick, the
  `CombatHitSource`, attacker and victim, sequence and blow as in `CombatHit`, the `HitDamage` after armour, its stagger damage (cut + blunt +
  pierce + extra stun), the victim's stumble threshold and `Kind` as the game picked it: `Heavy` past the threshold, else `Light` for a blow and
  `None` for a bolt (only a heavy bolt staggers). It answers the `BlowReactionKind` to use: `None` (swing, defence and task go on), `Light` (the
  swing and defence cut off, a small stumble unless one plays) or `Heavy` (the big stumble, which knocks back); more kinds may come. Filters run
  serially where the hit lands, in system order, each seeing the earlier one's answer, and must answer from the world and the ask alone. A throw
  or an answer that is no kind keeps the reaction and disables the filter for that world; the fault enters the state hash. Engine API, not in
  the original. **Observed** by a scratch run (not in the repo): an unchanged answer keeps hash and log, `None` for every hit changes the duel
  the same on 1 and 4 threads, an invalid answer is asked once and hashed.
- **Combat speed:** a registered system implementing `ICombatSpeedFilter` (`Meitou.Simulation.Combat`) is asked `Rate(World, in
  CombatSpeedAsk)` for every attack and block play rate the game computes (`CombatSystem` rate: a swing's or a block's start, the chase
  lead, the HUD's figures): the tick, the character, `Kind` (`Attack` or `Block`; dodges play at 1 and are not asked) and the rate after the
  game's caps (1.2 attack, 4 block). It answers the rate to use, which may pass the caps. Filters run in system order, each seeing the rate the
  earlier ones left, on any thread and concurrently (the combat act phase is parallel), so a filter must be quick, thread-safe and a pure read
  of the ask and of world state the tick has settled. A throw or an answer that is not a finite number above 0 leaves the rate as it came; the
  filter is still asked for the rest of that tick and not from the next, and the fault (its first tick) enters the state hash. Without a filter
  nothing is asked. Engine API, not in the original. **Verified** by `CombatSpeedFilterTests` (a duel: attack and block rates asked, an unchanged
  answer leaves log and hash as they were on 1 and 4 threads, a doubled attack rate halves the swing; a NaN answer is asked in one tick only and
  hashed). Two more kinds, same rules: `Reload`, asked as 1 when a crossbow reload starts (the reload takes the game's time divided by the
  answer), and `Projectile`, a bolt's flight speed in units a second, asked as the shot is fired and for the aim's lead (turrets are not asked).
  **Observed** by a scratch run (not in the repo): both asked, an unchanged answer keeps hash and timing on 1 and 4 threads, a doubled reload
  rate and a halved bolt speed move the first hit earlier and later.
- **Armour:** a registered system implementing `IArmourFilter` (`Meitou.Simulation.Combat`) is asked `Piece(World, in ArmourAsk)` for each
  armour piece a character wears, every time a hit (melee, bolt, execution) is about to go through its stack: the tick, the hit's source, the
  wearer, the worn `ItemInstance` the piece was built from (`Fighter.ArmourItems`, same order as `Fighter.Armour`; null for a piece made
  without one), its index and the `ArmourPiece` with its defences. It answers the piece to use, so a mod lowers a worn item's protection or
  raises an enchanted one's; coverage stays the record's. Filters run serially where the hit lands, in system order, each seeing the piece as
  the earlier ones left it, and must answer from the world and the ask alone. A throw or a defence not finite or outside the game's range (cut
  0 to 0.9, blunt 0 to 0.8, pierce from 0, cut-into-stun 0 to 1) keeps the piece as it came and disables the filter for that world; the
  fault enters the state hash. Without a filter the fighter's own pieces are used and nothing is built. Engine API, not in the original.
  **Verified** by `ArmourFilterTests` (a duel: every worn piece asked per hit, zeroed defences stop nothing, an unchanged answer changes neither
  hits nor hash on 1 or 4 threads; an out-of-range answer is asked once, keeps the piece and is hashed).
- **Defences:** a registered system implementing `ICombatDefenceObserver` (`Meitou.Simulation.Combat`) receives `Defended(World, in
  CombatDefence)` once per melee blow the defender blocked or dodged, after its counts, XP, sound and combat log entry: the tick, the attacker,
  the defender, the attack's sequence and blow (as `CombatHit`'s), `Kind` (`Blocked`, also for a dodge technique that counts as a block, or
  `Dodged`), `Parry` (a weapon's parry, the one that throws sparks) and whether the defender was the attacker's chosen target. Only melee blows
  are reported. Observers are called serially in Commit, in system order; they may read the world and change their own state,
  and must not change characters or other world state in the call. One that throws is logged and disabled for that world, and the fault enters
  the state hash. Without an observer no payload is made. Engine API, not in the original. **Verified** by `CombatDefenceObserverTests`
  (a duel: one report per logged block or dodge, the same on 1 and 4 threads, the run unchanged; a throwing observer called once, its fault hashed).
  A registered system implementing `ICombatDefenceFilter` is asked `Defence(World, in DefenceChoiceAsk)` each time a melee fighter decides how
  to meet a blow on its way: the tick, defender, attacker, sequence and blow, the blow's side (technique direction), whether the defender is
  stumbling, the game's block and dodge chances in percent (an armed fighter rolls the block, one that cannot block the dodge) and `Technique`,
  the game's pick as an index into `CombatSystem.Techniques` (-1 none). It answers the technique to use: -1 (no defence, none tried again for a
  while, as after a failed roll) or a block or dodge technique, a block that is not a dodge only for a defender that can block. Filters run in
  system order, each seeing the earlier one's answer, in the combat act phase on any thread and concurrently: quick, thread-safe, a pure read of
  the ask and of world state the tick has settled; state of its own about a defender only from that defender's asks (each defender chooses on
  one thread). A throw or an answer against the rule keeps the technique; the filter is still asked for the rest of that tick, not from the
  next, and the fault (its first tick) enters the state hash. Engine API, not in the original. **Observed** by a scratch run (not in the repo):
  an unchanged answer keeps hash and log and is asked the same on 1 and 4 threads; -1 stops every block and dodge; always the dodge technique
  turns every stopped blow into a dodge, the same on 4 threads; an out-of-range answer is asked in one tick and hashed.
- **Target choice:** a registered system implementing `ITargetScoreFilter` (`Meitou.Simulation.Combat`) is asked `Score(World, in
  TargetScoreAsk)` for every candidate the game scores (`TargetScore.Score`; a dropped one is not asked): the tick, chooser, target, `Kind`
  (`TargetChoiceKind`: `Fight` a fighter's own choice, `Join` the attacker of a protectee or another joiner's pick, `Look` the aggro look,
  `Assault`, `Turret` a manned turret's gunner; more may come), the `TargetCandidate` facts and the score. It answers the score to use; the
  best wins. A `Turret` score is the turret's own (closeness x arc, with its weights for being seen and for the current target), on its own
  scale: at 0 or below the candidate is not taken, so 0 refuses it. A Shoot At order the turret keeps (its target alive, free, not down and not
  friendly) is not scored, so only the engagement filter can refuse it; when it is not kept, the ordered target and the current target are
  asked before the turret's passes, so one candidate can be asked more than once a tick. Asked per manned turret per tick for each candidate
  a pass scores above 0 (the first pass's enemies; the others only when it finds none). Filters run in system order, each seeing the earlier
  one's answer, on any thread and concurrently: quick, thread-safe, a pure read of the ask and of world state the tick has settled. A throw or a
  non-finite answer keeps the score; the filter is still asked for the rest of that tick, not from the next, and the fault enters the state hash.
  `TargetCandidate.ChooserHasTarget` is true in a fighter's own choice while it fights someone (the original's `AI::chooseBestAttackTarget` given
  a valid old target), false in the other choices; no engine score reads it. The ask's `CombatMode` is the original's last flag of that call
  (`FUN_14059e300` param_7, the range clamp: set by the in-fight chooser only, **Verified**), true for `Fight`; `LawEnforcer` its flag before
  (param_6, which adds a term from the candidate's state broadcast `+0xa0`, **Observed**), false in every kind, as Meitou scores no such term.
  Engine API, not in the original. **Observed** by a scratch run (not in the repo; a 1-against-2 fight, `Fight` asks only): an unchanged answer
  keeps hash and log and is asked the same on 1 and 4 threads; lowering one candidate's score changes the pick, the same on 4 threads; a throw or
  a NaN or infinite answer keeps the scores, is asked in one tick and is hashed.
- **Engagements:** a registered system implementing `ICombatEngageFilter` (`Meitou.Simulation.Combat`) is asked `Allows(World, in EngageAsk)`
  whether a fighter may take on a target: the tick, attacker, target, `Kind`, whether the target is the player's pick (an attack order the
  player gave, or the current target such an order named) and whether the fight is a defence. `EngageKind.Start` is every fight start
  (`CombatSystem`'s single start: the player's order, a defence, a goal's or squad's join, an arrest, an NPC order's assault, Attack All),
  asked serially once the game's own tests pass; refused, the fighter does not fight. The check of Attack All and of an assault asks it too, before
  the start: refused, the order waits in the queue. `Choice` is every candidate of a target choice (a
  fighter choosing whom to fight next, `CombatSystem.BestAttackerOf` for a joiner, a manned turret's gunner choosing whom to shoot), asked on
  any thread; refused, it is passed over for the next best. A turret's Shoot At target is asked as the player's pick: refused, the turret
  chooses as if no order were given while the order goes on. The aggro look and an assault choose without it: what they pick starts a fight,
  which asks `Start`. More kinds may come. Filters run in system order until one refuses; quick, thread-safe, a pure read of the ask and of world
  state the tick has settled. A throw allows that ask; the filter is still asked for the rest of that tick, not from the next, and the fault
  enters the state hash. Without a filter nothing is asked. Engine API, not in the original. **Observed** by a scratch run (not in the repo):
  allowing all keeps hash and log on 1 and 4 threads with the same asks; refusing all leaves a duel without a blow; refusing one side's start
  leaves it without a swing; a throwing filter is asked in one tick, the duel as without it, the fault hashed.
- **Stock fills:** a registered system implementing `IStockFillFilter` (`Meitou.Simulation.Trading`) changes what the vendor lists roll before it
  is placed: every trader's stock (a homeless trader's worn bags too), building shop's containers and home's containers (a housed squad's, a
  barracks' or a house's; a squadless home's; a town's homes stocked when it is built; the server's loot respawn), serially in system order,
  before the item-created observers hear of the units. `Filter(world, fill, units)` gets a `StockFill` (tick; the squad whose own fill it is, -1
  for a home stocked by its town, at its build or by the loot respawn, and a squadless one; town site; faction; the SQUAD_TEMPLATE; `Home` for a
  home's containers rather than a shop) and may remove, change or add units; the special items are not offered. What a `--vendor-stock-mult`
  above 1 added is placed after the rest, also when a filter replaced it with a copy (`WithQuantity`); a unit a filter makes itself goes with
  the normal goods. One that throws is undone for
  that fill and disabled, and the filters after it are still asked. **Verified** by `StockFillFilterTests` (synthetic town: a building shop's
  fill, a squadless home's, a throwing filter).
- **Trade prices:** a registered system implementing `ITradePriceFilter` (`Meitou.Simulation.Trading`) is asked
  `Price(World, in TradeDeal, long price)` for every price the game asks: the trade window's stack and unit prices and the coins it takes,
  and an NPC shopper's purchase from a building's shop counter. The deal names the tick, the item record, the units, whether the customer sells,
  the customer (the player's character in the window, or the NPC shopper) and the shop's squad (-1 none); the filter returns the price to
  ask, so a mod gives a town's own faction a discount or marks prices up. Filters run in system order (mods in load order), each seeing the
  price the earlier ones left. A buy-back (undoing a trade of the open window) keeps its coins and is not asked. A filter must be a pure
  read, since the same price is asked again for the window and the payment; one that throws or answers a negative price is undone for that
  price and disabled for that world, and the fault enters the state hash. Without a filter nothing is built. Engine API, not in the original.
  `TradeDeal.Item` is the priced item itself (the window's stack, the shopper's unit; its `ModTag`, quality, level and maker), read only.
- **Sales:** a registered system implementing `ITradeObserver` (`Meitou.Simulation.Trading`) receives `Traded(World, in TradeSale)` once for
  every completed item deal, after the money and the goods moved: an NPC shopper's purchase of one unit from a town building's shop counter or one
  the player built (`TradeSaleKind.Shopping`), and the trade window's buys and sells (`WindowBuy`, `WindowSell`), a click or an item dragged
  across. The sale names the tick, the kind, the item record, the units, the price paid, the buyer and the seller (`TradeParty`: the character,
  none for a container's stock; its squad, -1 none; its faction, -1 none; a shop counter's seller is the player's faction), the site sold from
  (the stock container's fixture id or the counter's site id; "" in the trade window, whose stock is the trader's shop), whether the goods
  reached the buyer (a shopper's unit from an NPC's stock can be paid for and leave the stock without reaching it, [NPC
  purchases](game/economy.md#npc-purchases)) and whether it is a buy-back (`Buyback`: it undoes an earlier deal of the open trade window at that
  deal's own coins, so a mod that counts sales can take the earlier deal back instead of counting a second one; a deal that undoes only some of its
  units, as when they had joined a stack held before, is told as two sales, the buy-back units and the rest). A refused deal (no money, no
  room, caught fencing, smuggling) is not a sale. Slaves, animals, buildings, beds and bounties are not item deals and are not reported.
  Observers are called serially in system order (mods in load order); a trade made in the paused interface is told between ticks on the host's
  thread, with the coming tick's number. They may read the world and change their own hashed state, and gameplay changes go through commands. One
  that throws is disabled for that world and the fault enters the state hash. Without an observer nothing is built. Engine API, not in the
  original.
- **Storage use:** a registered system implementing `IStorageFilter` (`Meitou.Simulation.Items`) is asked `Allows(World, CharacterId who, string
  storage, StorageUse use, string? record)` for each storage the game's own searches would pick for a character: a hungry character's food store
  and a looter's (`Take`), a stash or ditch store for carried loot and resources (`Put`), a machine operator's source for its input (`Take`) and
  target for its output (`Put`), a townsperson's source for filling a town machine (`Take`), a builder's store of building materials (`Take`), a
  squad's ditch trip and a forager's store (`Put`). The storage is a player machine's site id or a container's fixture id; the record is the
  item's, or null when the search is not for one item (any food, whatever the character carries). A refused storage is passed over and the search
  goes on to the next. What the player does by hand (dragging items, a trade, an order to use a container) is never asked, so a mod keeps
  characters out of a store without locking the player out: "private chests", stores only one squad or faction uses, a quarantined store. The
  filter answers for every character the searches run for, the player's own working a job among them; it tells them apart by `who` (its squad,
  `Squad.Independent`, its faction). Filters run in system order (mods in load order); the first refusal wins. Some searches run on worker
  threads in the AI's parallel steps, so a filter must be quick, thread-safe and a pure read of its arguments and of world state the tick has
  settled (factions, squads, the storage's owner, its own system's serial step, the last finished tick). An order given while the game is paused
  (a build order's materials) asks it between ticks on the host's thread, with the coming tick's number. One that throws is answered as allowing
  for the rest of that tick and is not asked from the next tick on; the fault enters the state hash. Without a filter nothing is asked. Engine
  API, not in the original.
- **Ditch items:** a registered system implementing `IDitchItemFilter` (`Meitou.Simulation.Items`) is asked `Keeps(World, in DitchItemAsk)`
  (tick, carrier, `DitchKind`, item) for each carried item the game's automatic carry-off would take (`DitchKind.Resources`: the collection of
  Ditch all resources 242, the excess-loot store search of 114 and a town errand's ditch; more kinds may come). True keeps that item with its
  carrier: no storage is looked for or filled for it, and the trip goes on for the rest. Unlike Storage use it is asked per item, so a mod keeps
  some goods of a trip. The collection is read by the AI's planning on worker threads, so a filter must be quick, thread-safe and a pure read of
  the ask and settled world state; filters run in system order, the first keep wins. A throw answers "carry it off" for the rest of that tick,
  the filter is not asked from the next, and the fault enters the state hash. Without a filter nothing is asked. Engine API, not in the original.
- **Inventory arrange:** a registered system implementing `IInventoryArrangeFilter` (`Meitou.Simulation.Items`) is asked
  `Arrange(World, in InventoryArrangeAsk)` before every arrange the game runs: a window's ARRANGE (a character's main grid or worn bag, a
  machine's or container's storage, the trade window's stock; `InventoryArrangeReason.Button`), making room for a held item going back
  (`MakeRoom`) and the trade window's stock grid being built (`StockShown`); more reasons may come. The ask names the tick, the root inventory,
  its window (`ItemOwner`: a character, `Stock`, a machine's or container's site), the reason and the grids (`ArrangeGrid`: a grid and its
  section, `main` and/or `backpack_content`). It answers null (the next filter's, finally the game's arrange) or an `InventoryArrangement` of
  `ItemPlacement(item, x, y, rotated = null)`: every item of the grids placed once, in its own grid, inside it and overlapping none; the
  grids' items are then listed in placement order after their other sections' items, as the game's arrange lists them.
  `InventoryArrangement.MergeFirst` has the engine merge the grids' partial stacks first (the game's top-up, each stack topping up those before
  it in list order) and ask the same filter again with `Merged` set; a null answer then undoes the merge. Filters run serially in system order
  until one arranges. A filter must be a pure read; one that throws or answers an invalid arrangement (or `MergeFirst` twice) is undone for that
  arrange, which the next filter or the game then makes, and is disabled for that world; the fault enters the state hash. Without a filter
  nothing is built. `InventoryCommands.Arrange(world, root, owner, reason, bag = null)` is that arrange (both grids, or only the bag or only the
  main grid), for a mod's own button too; `Arrange(root)` and `Arrange(root, bag)` stay the game's and never ask the filters. Engine API, not in
  the original. **Observed** with a scratch program (placement, order, rotation, each invalid answer, throw, merge, hash, inert without a
  filter); no test yet.
- **Storage priority:** a registered system implementing `IStoragePriority` (`Meitou.Simulation.Items`) is asked `Priority(World, CharacterId who,
  string storage, StorageUse use, string? record)` at the same searches as `IStorageFilter`, for each storage the filters allow, and answers a
  `StoragePriority`: `Forbidden`, `Low`, `Deferred`, `Normal` (the default), `Preferred`, `Important`, `High`, `Critical`. The search takes the
  highest priority and, among equals, the storage it takes without one (the nearest, its own tie rule); `Forbidden` passes the storage over as a
  refusal does. Take and put are asked apart, so a store can be the last place things are put and the first they are taken from (put `Low`, take
  `Critical`: an overstock store). Systems combine as: any `Forbidden` wins, else the first answer other than `Normal` in system order (mods in
  load order); an answer outside the levels counts as `Normal`. In the Meitou UI the player sets each storage's own put and take level on its panel
  (`Machine.PutPriority`, `Machine.TakePriority`, saved with the building, [save](formats/save.md); under the Faithful UI the levels are kept but
  ignored, except on a server, `World.StorageLevelsApply`): its `Forbidden` wins too, and a level other than
  `Normal` comes before the systems' answers, which apply where the player left a storage at `Normal`. A squad's kept ditch trip keeps its storage while it still takes something (only
  `Forbidden` ends it). `world.StorageRank(who, storage, use, record)` gives the filters' and priority systems' combined answer (`Forbidden` for
  a refusal), so a mod ranks its own storage picks as the game's searches do. Same threading, paused-order and fault rules as `IStorageFilter`;
  one that throws answers `Normal`. Without a priority system or a storage's own level every search is the original's. Engine API, not in the
  original.
- **Production holds:** a registered system implementing `IProductionHold` (`Meitou.Simulation.Production`) is asked
  `Holds(World, in ProductionHoldAsk)` (tick, machine site id, item string id): whether production of that item there is paused. A paused item
  is not made (`ProduceStep`, unattended machines too; a furnace's burn waits), the operate job has no work there so the operator goes on to the next job, automatic
  machines' haulers (152/124) skip it, a bench brings its first queued craft whose item is free to the front and waits only when every queued
  item is paused, and a farm still harvests but is not replanted. An item is paused when any hold says so. Asked in parallel phases too: quick,
  thread-safe, a pure read, one answer within a tick. A throw counts as no pause; the hold is still asked for the rest of that tick, not from
  the next, and the fault enters the state hash. Without a hold nothing is asked. Engine API, not in the original.
- **World ready:** a registered system implementing `IWorldReady` receives `Ready(World, bool fromSave)` once, between ticks before the first
  (`world.Start` then says how: `WorldStartKind.NewGame`, `Load` or `Import`, with `SaveFolder` the full path of the save read, null for a new
  game; `Unknown` for a world the game host did not start; not saved, hashed or read by the engine, so a mod reads a file of its own or the
  original mod's beside the save there):
  after a save has loaded (`IModSaveData.Read` done and settings of mods no longer running dropped; an import counts as a save) or a new game has
  placed the player's characters (`fromSave` false), once that world is the running one, so the context's `Enqueue`, `Tick` and `PostSound` reach
  it. Systems are told in system order (mods in load order); one may change the world as a serial phase does, so a mod sets its unsaved runtime
  settings (a held platoon, a sleeping town) back on here, also for a save made without its own saved state. One that throws is logged and the
  others are still told; a mod's system is also stopped, with a notice, as for a throw of one of its phases (Tick systems above). Engine API, not
  in the original.
- **Goods taken:** a registered system implementing `IGoodsTakenObserver` (`Meitou.Simulation.Crime`) receives
  `GoodsTaken(World, in GoodsTaken)` when one of the player's characters takes goods that are not its own by hand: a held item dragged or
  given out of an owned container or another character, a click take out of an owned container or a town machine, a right-click loot take off
  a body (not the take-all loot, NPCs' own looting or money). The report names the tick,
  the taker, the owning faction (-1 none), the character taken from (none for a container or machine), the site ("" for a character), the
  item record, the units and whether the taker was caught (the goods stayed). It includes takes the game makes no crime of, such as the
  player's own characters taking from a container of the player's faction or out of the player's own machines (a storage's grid or a
  machine's output, by drag or click; owner the player's faction), so a mod can judge them by its own law or track where goods went. Observers are called in
  system order once the goods have moved (the units that moved) or the taker was caught; they may read the world and change their own state,
  and gameplay changes go through commands.
  One that throws is disabled for that world and the fault enters the state hash. Without an observer nothing is built. Engine API, not in
  the original.
- **Raid endings:** a system implementing `IRaidObserver` (`Meitou.Simulation.Population`) receives `RaidEnded(World, in RaidEnd)`
  once when a hostile campaign against a player town enters its final phase. The notice names the target town, attacker faction,
  campaign record and faction-local instance id. It distinguishes defeat, retreat, victory with open defences, assault time limit,
  return home, a campaign ending without an assault phase, and `Won`, the win of a campaign with a rule of its own (a town held for 12 hours, a
  trader's visit over). The existing `Reached` and `FoughtPlayer` flags distinguish a
  fight at the target from a march that failed before arriving. Open defences describe the engine's victory condition. They do not
  report whether a unit crossed a wall or gate. The notice runs in serial phases and is not saved or replayed after a load.
- **Crimes:** a registered system implementing `ICrimeObserver` (`Meitou.Simulation.Crime`) receives `CrimeNoted(World, in CrimeEvent)` for each
  change the crime rules make to a character's pending crime or bounties ([rules](simulation.md#crimes-and-bounties)), by `CrimeEventKind`:
  `Pending`, a crime set on a culprit (every code the game sets, among them the assaults it notices: an unprovoked attack order, an NPC's landed
  blow or aimed bolt, a stealth knock-out swing, a hit between the police and another); `Witnessed`, the first witness to react; `Booked`, a bounty
  raised (a witness's or a fence's booking, a dialogue line assigning one: the speaker is the witness, the line's amount is added, and the code
  and victim are those of the target's pending crime, which the line marks booked, if it has one; or a mod's `AssignBounty`, below: no witness
  and no crime); `Lapsed`, a pending crime ended, booked or not
  (its timer ran out, a crime of another code replaced it, or the character was recruited, bought free, dismissed or stored off screen with its
  squad, the dead with it); `Expired`, a bounty run out; `Cleared`, a bounty removed otherwise (a fine or a bail paid, a release from prison,
  dialogue, the debug menu, a mod's `ClearBounty`). Each once: a crime already pending with the same code is only refreshed and not reported again, and an assault by a
  culprit with another crime pending only raises that crime's timer. So every `Pending` is followed by one `Lapsed` unless the character leaves the
  world first (a body that decays or is unloaded, a squad despawned: its crime goes with it; a dead character's crime otherwise stays frozen), and
  every bounty raised in the world is `Booked` before it is `Expired` or `Cleared`; an ending is per faction entry, so several bookings may precede
  one. A bounty no faction books (`BountyLedger.NoFaction`, the original's null key: a crime, spawn bounty or dialogue line of a faction with no
  booking faction) has no events at all. A character brings the bounties it has when it enters the world (a save's, a squad loaded again, an NPC's rolled spawn bounty) with no event,
  and character ids are given anew at every load, so a mod reads `CharacterCold.Bounties` and `CharacterCold.Pending` for a character it has not
  followed (new characters since its last look by `CharacterCold.SpawnedTick`), and ignores an end it never saw begin. The event names the tick, the
  culprit, the `CrimeCode` (none for an expiry or a clearing, whose entry holds several), the faction (the victim's, the witness's, the booking
  faction's or the entry's), the bounty in all for a booking, an expiry or a clearing, the witness, and the pending crime's victim, its faction and
  the building robbed (`VictimHolder`; none, -1 and null otherwise). Observers run serially in system order once the crime system has made the
  change, inside the step that made it. During a tick that is on the thread running it (the combat commit, the crime and sight sweeps, task starts,
  the carry, lock, arrest and prison steps). The paused interface's commands run between ticks on the host's thread, and their events carry the
  coming tick's number: the dialogue window pauses the game, so a bounty a line assigns or clears, a line's crime alarm, recruiting and buying a
  character free normally arrive this way, as do character trades, squad commands (a dismissal), a theft by hand and a fence's sale while paused.
  Observers may read the world and change their own hashed state, and gameplay changes go through commands. One that throws is disabled for that
  world and the fault enters the state hash. Without an observer no event is built. `CrimeSystem.BookingsOf(tick)` still lists the tick's bookings
  that had a witness (the arrest system's trigger). `CrimeSystem.AssignBounty(world, character, faction, amount)` adds a bounty as dialogue's
  assigned one does (the original's own step, which a new NPC's rolled bounty also takes): under the faction's booking faction (its `legal
  system`, else itself when it books bounties), the time of the last raise stamped, so it lasts 0.04 hours per cat and for ever from 10000; no
  pending crime is touched and no message posted. It returns the entry's new amount, -1 for an amount of 0 or less, a character not in the world
  or a faction with no booking faction. `CrimeSystem.ClearBounty(world, character, faction)` removes that entry and returns its amount (0:
  none); relations and recognition stay. Both are for serial phases and `IWorldReady`, once per event. Engine API, not in the original.
  `EndReason` distinguishes ended pending crimes and cleared bounties. A fine is reported when the dialogue line already
  deducted its full payment. `EndTown` is the jail or local town when known, otherwise the culprit's status town, or
  `CampaignTown.None`. It describes where the ending happened. Witness death does not itself clear a crime.
- **Bounty payments:** a registered system implementing `IBountyPaymentObserver` (`Meitou.Simulation.Crime`) receives
  `BountyPaid(World, in BountyPayment)` once for a positive native payout, after the money reaches the player and the bounty is marked
  claimed. It applies to a desk claim or a cage handover. The event gives the tick, claimant, target, paying faction (the desk
  speaker's or cage owner's faction), and actual cats paid. Observers run serially in system order. They may read the world and
  update their own hashed state. Gameplay changes go through commands. A throwing observer is disabled for that world and the
  fault enters its state hash.
- **Items used up:** a registered system implementing `IItemUseObserver` receives `ItemUsedUp(World, in ItemUsed)` inside the step that
  used an item, once the item has changed: the tick, the `ItemUseKind`, the item record's string id, the user (none for a machine, a
  research order or an upgrade pulling from the building's own stock), the building it went into or came from (a construction, machine or
  research bench site, a cut fixture, a food store bitten from; else null), the amount (charges for `Eaten`, `FirstAid` and `Ammunition`, where one bolt shot is one
  charge; else units) and whether a whole unit left the inventory or storage. The kinds: food bites (each bite, the eater's own, its
  backpack's or a squad mate's backpack's food, or a food store's with a full bag; a limb counts as the bite it gave), first-aid, robot and splint kit charges spent, crossbow
  shots, building materials delivered or pulled from the building itself (a later dismantle's refund is not reported), tools broken
  cutting locks or shackles, maps read, blueprints learned, machine inputs (production, crafting, generator fuel, farm water, furnace
  smelting), research costs, and the units of the clicked stack a mod's item use took out of the user's inventory, whatever the handler
  did with them (charges or other items it spends are not seen). Every use runs in a serial step; callbacks run in system order, may read
  the world and change their own hashed state, and must not change items, characters or other world state, since the step may still be
  walking them: gameplay changes go through commands. Without an observer no payload is made. A throwing callback is logged and disabled
  for that world; faulted registrations enter the state hash.
- **Relation changes:** a registered system implementing `IRelationChangeObserver` receives `RelationChanged(World, in RelationChange)`
  once per change of a faction relation, after the change and its threshold message: the two factions (the player's row comes as the other
  faction's view of the player), the value before and after, and a `RelationCause`: its type (a deed, a witnessed crime, a captive sold or a
  slave bought free, dialogue, war declared or ended, a debug command), the deed's kind, the acting character (none for a debug command) and
  the deed's victim. One killing blow reports each of its events (killed, hit, knockout, killing blow); first aid reports each update. An
  ended war counts when its flag clears even if the value does not. Loads, a new game's start values, global trust, rank and direct
  `FactionRelations` writes are not reported. Callbacks run serially in system order inside the serial step that made the change; they may
  read the world, change their own hashed state and change relations (a change made through `PlayerRelations` during a callback is not
  reported again), and must not change characters or other world state. A throwing callback is logged and disabled for that world, as for
  combat; faulted registrations enter the state hash.
- **Deaths:** a registered system implementing `ICharacterDeathObserver` (`Meitou.Simulation.Bodies`) receives `Died(World, in CharacterDeath)`
  once per death: every loaded character's, whatever killed it (a blow, bleeding out, hunger, a wound worsening, a death item taken, being
  eaten, the rack, the debug kill, another system's kill), and each member of an unloaded platoon an off-screen fight kills (the winner's
  losses and the whole losing platoon; a winner whose members were never made loses no one, a loser never made counts its size). The payload
  names the tick, the dead character (none off screen, where the member is no character), its record ("" for an off-screen member never made),
  faction (the platoon's off screen) and platoon (-1 none), the medical `DeathCause` (`None` off screen), the `DeathSite` (melee, bolt,
  execution, butchered, eaten, rack, off-screen fight, or other; `Blow` and `OffScreen` read it), and the killer with its faction: the attacker
  of a killing melee blow, bolt or execution (it may have left the world since; its faction is then -1), the butcher of a body that died of a
  death item taken, the eater of a captive eaten alive; none (and -1) for bleeding, hunger, a wound worsening, the rack or the debug kill,
  whoever hit the character before (no credit rule). An off-screen death names no killer but the winning platoon's faction. Observers run
  serially, never during a parallel phase, in system order: at once where a blow, a butchering, a meal, the rack or an off-screen fight killed;
  else in a sweep in slot order after the parallel phases (the body's tick, and the inputs' debug kill) and again after the slow world, or as
  the dead character leaves the world, whichever comes first. So the order never depends on the thread count, but it is not the order of death
  within a tick (a debug kill in the inputs is told after the bolts of the schedule). During a tick the call runs on the thread running the
  tick; the paused interface's commands between ticks (the dialogue window's choices, character trades, squad, item and trade commands) tell
  theirs at once on the host's thread, with the coming tick's number: in the stock game, a death item taken by hand. The dead character is
  still in the world's table during the call (a member of a squad being stored off screen has its in-world state, such as its AI and pending
  crime, already cleared); a body loaded dead is never reported. Callbacks may read the world and change their own hashed state, and must not
  change characters or other world state (gameplay changes go through commands). One that throws, or that removes the dead character itself,
  is logged and disabled for that world (the removal it made stands, and is not made twice); faulted registrations enter the state hash.
  Without an observer no payload is made and no death watch is kept. Engine API, not in the original. `Deaths.Kill(world, character)` (and the
  collection overload) runs on demand when called by a mod (zero per-tick cost when unused), killing living characters in place without crime
  attribution and leaving their bodies and inventories for normal death handling (serial phases; returns false / 0 during the parallel phase or for
  an unknown, already-dead or raceless character; **Verified** by `PublicKillTests`). A mod that kills a character
  itself reports the death with its killer and site at once with `Deaths.Report(world, victim, killer, site)` (serial phases; nothing for a
  character not dead or already reported; else the sweep reports it with no killer).
- **Experience:** a registered system implementing `IExperienceFilter` (`Meitou.Simulation.Bodies`) is asked `Gain(World, in ExperienceGain)` for
  every experience gain the game makes to one of a character's own stats in the world (every `XpService` entry: combat, injuries, ranged and
  turrets, moving, sneaking, assassination, thievery, lockpicking, building, machine work, training dummies, first aid, mass combat) and for a
  direct `CharacterStats.Gain` or an `XpService` call: the tick, the character, the stat, the amount
  and its `ExperienceSource`. A mod's own gain says what it is with `CharacterStats.Gain(stat, amount, cap, source)` (`ExperienceSource.Work`
  for a cook at a stove, a trainer at a post); without a source it is `ExperienceSource.Other`. It returns the amount to add, so a mod scales experience by squad, faction, stat or source, or cancels it (0).
  Filters run in system order, each seeing the amount the earlier ones left, until one answers 0. For a gain through the core curve, the amount
  is the one the curve takes, after the XP settings (Squad XP or the skill's own, a mod's skill always Squad XP; Others' XP); only an amount in
  the curve's range (above 0, at most 20) is asked,
  since the curve adds nothing for any other (a raw amount above 20 is dropped and a filter cannot bring it back), and the answer is held as that
  setting is: to 20, and with no raise for a stat at or past a training dummy's cap. First aid and mass combat add straight, past the curve:
  their amount is the one added, and the answer is held as the setting is there too: no raise for the stat first aid trains (medic, or robotics
  with a robot kit) at or past 100, none needed for mass combat (nothing reads it). A character's stats are bound to it as it enters the world
  and cleared as it leaves, so its gains are filtered from its first step. Gains happen in the parallel phases too, so a filter runs on any
  thread, concurrently: it must be quick, thread-safe and a pure read of the gain and of world state the tick has settled (its own system's
  serial step, the last finished tick), and must not grant experience itself. The paused interface's commands between ticks (the dialogue
  window's choices, character trades, squad, item and trade commands; in the stock game a theft's or a fence's thievery) ask it on the host's
  thread, with the coming tick's number. A code mod's skill is asked about as the game's stats are, its `ModSkill.Stat` as the gain's
  stat and its level as `Level`: `ModSkill.Gain` (as `ExperienceSource.Other`), `CharacterStats.Gain` with its number, and the combat
  experience a weapon naming that skill trains into it (`meitou skill`, Weapon types below). A filter that throws,
  or answers an amount that is negative or not finite, leaves that gain as it came and is logged once; it is still asked for the rest of that
  tick and not from the next, and the fault (with its tick) enters the state hash. Without a filter nothing is bound or built. Engine API, not in
  the original. The gain also carries `Level` (the stored level before it) and `Cap`: the core curve's top (101, or a training dummy's level;
  the curve adds amount x ((cap - level) / cap)^2), or for an amount added straight the level from which no raise is taken (first aid's 100,
  mass combat's infinity). A filter that overrides the default method `Adjust(World, in ExperienceGain)` returns the gain to make: its amount
  and cap are taken (a cap above 0, else a fault as above), and the hold rules then use that cap, so a level cap above 101 trains on its own
  curve. The default `Adjust` is `Gain`'s amount with the cap unchanged.
- **Need rates:** a registered system implementing `INeedRateFilter` (`Meitou.Simulation.Bodies`) is asked `Rate(World, in NeedRateAsk)` for
  each body update's rate of a need of every character in the world: the tick, the character, `NeedKind` (`Hunger`: the race's hunger rate
  times the situation factor, the multiplier on hours / (starvation time x hunger time option) the hunger meter loses; more kinds may come)
  and the rate. It answers the rate to use; the HUD's hunger figure is asked too. Runs in the parallel body step: quick, thread-safe, a pure
  read of the ask, the character's own state and world state the tick has settled. A throw or an answer that is negative or not finite keeps
  the rate; the filter is still asked for the rest of that tick and not from the next, and the fault enters the state hash. Without a filter
  nothing is asked. Engine API, not in the original.
- <a id="shelter"></a>**Shelter:** a registered system implementing `IShelterSource` (`Meitou.Simulation.Weather`) shelters places no building of the game
  covers (caves, tents, awnings): `ShelterAt(World, in ShelterAsk)` answers for a point (a character's feet, a building's position) `None`, `Roof`
  (the region's weather does not reach a character or take a corpse's flies, no rain on a farm or rain collector)
  or `Enclosed` (also no acid ground, burning or gas, no wind for a generator, a light building works by day, a hydroponic farm grows as in a
  building whatever the biome, and the weapon's indoors modifier in the fight and on the HUD). The most sheltered answer of all
  mods counts. It makes no building: `Sight.Inside`, floors, ownership, orders, sight and what is drawn (rain, lamps, a turning rotor) stay as they
  are, acid water still burns, and the game's own `is shelter` buildings keep stopping acid rain alone. Asked in the parallel phases for each
  character and each light, farm, rain collector and wind generator not in a building, every update: quick, thread-safe,
  a pure read of the ask and world state the tick has settled. A throw or
  an unknown answer is `None`; the source is still asked for the rest of that tick and not from the next, and the fault enters the state hash.
  Without a source nothing is asked. Engine API, not in the original.
- **Combat reads** (`Meitou.Simulation.Combat` / `Bodies`; pure reads of the settled tick, any thread): `CombatSystem.AttackSkill(world, slot)`
  (the melee attack skill every blow is contested with: the fist rating unarmed, else trained melee attack plus the gear's and weapon's attack
  bonus, indoors modifier, less the dust penalty), `MeleeDefence(world, slot, guard)` (the block contest's defence) and `EffectiveDodge(world,
  slot, guard)` (the original's `CharStats::getDodge`: stored dodge plus the gear's dodge term, through encumbrance and legs, the guard bonus for
  a guarding unarmed fighter), null for no fighter; `CharacterFacts.UnderMeleeAttack(world, slot)`, the original's
  `isLiterallyUnderMeleeAttackRightNowForSure` (Character `+0x2b0`, **Verified** getter decompile `FUN_140333cd0`): an immediate threat within
  40, the AI's states 16, 39 and 158. Engine API.
- **Medical reads** (`MedicalState`, `Meitou.Simulation.Bodies`; pure reads as of the last medical tick, any thread), named after the original's
  `MedicalSystem` tests ([character-stats](game/character-stats.md#medical-tests)): `ProbablyDying`, `CanGetUpWakeUp`, `ReallyHungry`,
  `CanKick`; `isCrippled` is `Crawling`, `isInBloodlossTrauma` is `BloodKo`, and per-tick stump bleed is `ExtraBloodLoss`. Engine API.
- **Health changes:** a registered system implementing `IHealthChangeObserver` (`Meitou.Simulation.Bodies`) receives `HealthChanged(World, in
  HealthChange)` for every change of a body part's flesh, stun, bandage or splint (`HealthValue`, the part's index in `MedicalState.Parts`, which are in `BodyPartTemplate.PartOrder`) or
  of the blood (part -1) of a character in the world, whatever made it, with before and after and a `HealthChangeKind`: `Hit` (melee, bolt,
  execution, a martial artist's punch on itself), `Body` (bleeding, blood regained, healing, stun recovering, a wound worsening), `FirstAid`
  (bandage, wound closing, splint), `Environment` (acid water and ground, acid rain, burning, gas, dust), `Eaten`, `Rack`, or `Other` (any
  change no step names: debug commands, dialogue, a mod's own change, off-screen recovery). One step's changes to one value are told as one.
  Calls run serially once per tick after the slow world and the deaths' sweep, in slot order, each character's changes in the order its steps
  made them, or as the character leaves the world (a character coming back is taken in afresh, its off-screen changes not told); a character's
  first look tells nothing. Callbacks may read the world and change their own hashed state, not characters or other world state. A throw
  disables the observer for that world, and the fault enters the state hash. Without an observer nothing is looked at. Engine API, not in the
  original. **Observed** by a scratch run (not in the repo): a duel's changes are the same list on 1 and 4 threads, and its hash and log are
  unchanged by the observer.
  `CrimeSystem.StealRoll(World, CharacterId thief, CharacterId watcher, float chance, int faction, CharacterId victim)` runs the game's steal
  roll for a mod's own theft (serial phases): the watcher (none or gone: nobody) misses the thief when a draw falls under `chance` (0 always
  caught, 1 or more never); caught, the game's outcome follows (a watcher in bed may only speak, else it gets up, says event 8 and remembers the
  thief, which gets a Theft, timer 30, against `faction` with `victim`), and thievery XP as for the game's own rolls. It sets no pending crime
  first (`SetPending` does). True when caught. **Observed** by a scratch run (not in the repo): the same result, pending crime and hash as the
  private roll called as the Disarm port called it, at chances 0, 0.5 and 1.
- **Removals:** a registered system implementing `IRemovalVeto` (`Meitou.Simulation.Bodies`) is asked `Keep(World, in RemovalAsk)` before the
  engine takes a character, body or platoon out of the world for a `RemovalKind`: `CorpseDecayed` (12 game hours), `CorpseUnloaded` (in a zone
  not loaded), `PlatoonDespawned` (a platoon the population does not keep leaves the loaded world: despawned as it unloads, or thinned member by
  member; kept, it unloads with its characters stored and a knocked-out member in the zones holds it loaded, as for a kept one),
  `PlatoonOrphaned` (an off-screen platoon not kept and not wanted counts towards its 60 s despawn; kept, the timer starts again) and
  `WildSquadDropped` (below); more kinds may come. `RemovalAsk.Platoon` is the platoon's id (`world.Platoons.Find`) for a platoon kind, -1
  otherwise, and `Character` none for a platoon kind. True keeps it this time; it is asked again when the rule would take it next. Vetoes run in
  system order until one keeps it: serially for the corpse kinds, `PlatoonDespawned` and `WildSquadDropped`, on any thread for `PlatoonOrphaned` (the
  off-screen step is parallel), so a veto is quick, thread-safe and a pure read of the ask and of world state the tick has settled. A throw lets the
  removal go ahead; the veto is still asked for the rest of that tick, not from the next, and the fault enters the state hash. A squad stored off
  screen takes its dead with it, unasked, as does a server operator's RCON `remove`. Engine API, not in the original.
  A veto finds the characters of a platoon in its squad while it is in the world, in `Platoon.Stored` when stored off screen and, for a save's
  platoon off screen (made since the load or not), in `Platoon.Saved` (`LastingIds.IdOf`, Character ids, below).
  `WildSquadDropped` is asked when a sector's homeless squad or a nest's would leave the world unkept: with kept wild squads off, as its site unloads
  or it walks into an unloaded sector; with them on, as its sector unloads with more squads than it keeps or it walks into an unloaded sector that is
  full. It is asked member by member (`Character`, living or dead while in the world) until one is kept, and not for a squad nobody in lives. Kept,
  the site keeps the squad, as it keeps a town's occupier, and makes it again where it stood when it loads, asking no more until then (but for slaves
  whose master is dropped meanwhile). The slave squads of the site that obey it are kept with it, unasked, and so are theirs; one whose master is
  dropped is asked for itself. With kept wild squads on, that takes in the slaves of a dropped master that a wild site keeps out of the world
  already, who have no `CharacterId`: asked once, `Character` none and `Stored` the squad, whose members a veto tells by `Cold.LastingId`.
  A kept squad that is not intact is not charged to its nest's pool and does not lower its faction's
  prosperity, as an intact one is not. One kept past the sector's count takes a place in it, so the next squads to leave there find it full: keep only
  what you need. A save made while the site is unloaded holds a kept squad's members, living and dead (as every squad a wild site keeps). After a
  load a kept squad is a save's platoon, asked as one; as any platoon off screen it may meet an enemy, which `IOffscreenFightRule` decides, not
  this veto, and a nest's that lost most of its members is made afresh from its template as its nest loads, as the original's, unasked.
  **Observed** by a scratch run (not in the repo) of the roaming town without kept roamers: a veto keeping nothing keeps the hashes on
  1 and 4 threads; keeping `PlatoonDespawned` stores the leaving platoons' characters; keeping both kinds stops the orphan timer, the same
  hashes and asks on 1 and 4 threads; a throwing veto is asked once and hashed.
  `WildSquadDropped` **Verified** by `WildTests` (synthetic sectors and a nest): a Faithful unload keeps a vetoed squad (by a dead member too), with
  its slaves unasked, and it comes back where it stood; an unload and a refile past a full sector keep one; slaves are asked for as their master is
  dropped, those out of the world too, and stay kept; slaves of slaves go or stay with their master, and kept slaves obey the squad he comes back
  as; a kept nest squad not intact is not charged to its pool; a squad nobody in lives, and an unload
  within the sector's count, ask nothing; a veto keeping nothing gives the hash without one, kept wild squads on or off; a throw
  drops the squad, unless another veto keeps it; the same hash on 1 and 4 threads; kept squads in `KeptIds()`; saved either side of a load, it comes
  back, its dead with it, and is kept as a platoon, also loaded far from it, past the orphan timer (`IdOf`).
- **Part maximum:** a registered system implementing `IPartMaxFilter` (`Meitou.Simulation.Bodies`) is asked `Max(World, in PartMaxAsk)` for each
  body part of each character at the start of its body step, before its medical tick: the tick, character, part index, its LOCATIONAL_DAMAGE id
  and `HealthPart.StoredMaxHp` (base x multiplier x scale - wear, the original's `HealthPartStatus::maxHealth` `FUN_140296c70`, **Verified**).
  The answer holds as a factor on the stored maximum until the next step, and `HealthPart.MaxHp` (the medical tick, hits, the health panel,
  every reader) returns it: a getter-only bonus, as a hook on the original's `maxHealth` (Limb Toughness's mode 0); what is saved stays the
  game's terms. Not asked for a stored maximum of 0 or below. Filters run in system order, each seeing the earlier answer, in the parallel body
  step: quick, thread-safe, a pure read. A throw or an answer not finite and above 0 keeps the maximum; the filter is still asked for the rest
  of that tick, not from the next, and the fault enters the state hash. Without a filter nothing is asked and the factor is 1. Engine API. A mod that instead sets `HealthPart.HpMultiplier` of a growing animal keeps its factor: ageing multiplies the multiplier by the size ratio (an unchanged one gets the size), so the medical tick heals to the raised maximum.
- **Inventory access:** a registered system implementing `IInventoryAccessFilter` (`Meitou.Simulation.Carrying`) is asked
  `Access(World, in InventoryAccessAsk)` wherever the game decides how the player's characters may handle another character's inventory: the
  right-click menu's Inventory and Loot rows (`CharacterSnapshot.CanOpenInventory`, every character each published frame), an open-inventory
  order and its window staying open, a take-all loot order, the reach to the character, and the crime, stolen mark and steal roll of every take
  (take-all, right click, drag) and give, the stealing chance an item's tooltip prints and whether a held item came from the player's own
  window (give range, dropping). Only the player's characters' handling is asked: an NPC's, a captive's or an animal's loot is the game's.
  A standing character the game does not open but a filter does gets the menu's Inventory row. The ask names the tick, the opener
  (`CharacterId.None` for the menu's ask and an open order's first check, before the game picks which of the player's characters goes), the
  target, `Game` (the game's verdict) and `Access` (the answer so far); the answer is an `InventoryAccess`:
  `Open`, whether it opens at all, and `Own`, whether its belongings count as the player's own there (no crime, no stolen mark, no steal roll,
  a standing one reached as the player's own are). The game's verdict: open when down, dead, playing dead, carried, the player's own or (another
  faction's, in a bed or imprisoned) a pickpocket target; own for the player's characters. Opened but not own, a standing character is handled
  as a pickpocket target (each take rolls the steal check) and a down one as a body. So a mod lets the player manage the gear of characters it
  keeps in another faction (slaves, residents, hired companions) as the player's own, makes a standing stranger a pickpocket target, or keeps
  some bodies shut. `CarrySystem.AccessOf(World, CharacterId opener, int slot)` is the verdict after the filters. Filters run in system order
  (mods in load order), each seeing the one before's answer, on any thread and concurrently (the menu's ask runs in the parallel publish):
  quick, thread-safe, a pure read of the ask and of world state the tick has settled. A throw keeps the answer as it came; the filter is still
  asked for the rest of that tick, not from the next, and the fault enters the state hash. Without a filter nothing is asked. Engine API, not
  in the original.
- **Slave owners:** `FixtureRegistry.SetSlaveOwner(World, CharacterCold slave, CharacterId owner)` (`Meitou.Simulation.Locks`) makes a character
  the owner of a slave or escaped slave, as the original's owner handle names one: the far-escape rule measures to it, its going down frees the slave
  when no member of the master squad stands, the Obedient Slave job names it and saves write it as `slaver`. `CharacterId.None` or a dead owner gives
  back the stand-in, the master squad's leader; nothing happens for a free character. Freeing the slave or handing it to another master clears it.
  `FixtureRegistry.SlaveOwnerOf(World, CharacterCold)` reads the owner (the stand-in included; `CharacterId.None` for none). Serial phases or between
  ticks. Engine API, not in the original.
- **Bed search:** a registered system implementing `IBedFilter` (`Meitou.Simulation.Locks`) is asked `Allows(World, in BedAsk)` by the bed search
  (`FixtureRegistry.FindBed`: the go-to-bed goals, rescue, the bed orders' spare bed): the tick, sleeper, bed fixture id, its building and owner
  faction and `Allowed`, the game's verdict; it answers whether the bed may be taken. For a player character every free, reachable bed in reach
  is asked, so a filter admits one the game refuses (a rented inn bed, another faction's), weighed as an ally's (0.01 before the material,
  indoor and walls factors). For anyone else the beds the game takes are asked and, of those it refuses (another town's, an owner that does not
  let the sleeper in, beyond a townless squad's own and allied beds, the player's beds for a townless squad's carrier), the free, reachable
  ones within 3952.85 units; an admitted one is a candidate as the town's are (the nearest wins, after a free bed of the squad's home building).
  A squad's home beds, which a sleeper with a home takes before any other (`HomeBedClaims`, claimed in member order), are asked as beds the
  game takes: a refused one is not that sleeper's, and one refused every bed of its home searches as a sleeper whose home has none. So is the
  bed an autonomous player squad's member takes in its home (refused, the bed search stands in). Not asked: a bed the caller leaves out because
  another sleeper is on its way to it. Asked on each search, on each think of a sleeper with a home (its home's beds) and on the squad's claim
  pass. So a mod that rents out the player's beds admits them for visitors here and charges on its own tick (`Fixture.Occupants`, `Squad.Money`,
  `world.Player.Money`). Filters run in system order, each seeing the earlier answer, on any thread (the think searches too): quick, thread-safe,
  a pure read. A throw keeps the answer; the filter is still asked for the rest of that tick, not from the next, and the fault enters the state
  hash. Without a filter nothing is asked. Engine API.
- **Bed rest:** a registered system implementing `IBedRestFilter` (`Meitou.Simulation.Locks`) is asked `Keeps(World, in BedRestAsk)` whether a
  player's animal lying in a bed stays there: the tick, the animal, its bed fixture id and `Keeps`, the game's verdict (still wounded, #3844).
  Asked only where the animal would get up by itself (the Fixes setting "Animals get out of bed to fight" on, no order in its queue, nobody
  attacking it): an order or an attack gets it up whatever a filter says, and an animal the game holds anyway (the setting off, an NPC's) is not
  asked. So a mod keeps a tired animal lying until it has rested and then gets it up with an order. Asked by the planners (`Repertoire.CanLeaveBed`),
  on any thread: quick, thread-safe, a pure read. Filters run in system order, each seeing the earlier answer; a throw keeps the answer, the filter
  is still asked for the rest of that tick, not from the next, and the fault enters the state hash. Without a filter nothing is asked. Engine API.
- **Sleep clock:** `CharacterCold.BedUsedHours` is the game hours of the last update of a bed the character lay in (status `+0xc0`, stamped by
  `Task_UseBed`'s update, which row 98's desire reads; **Observed** as the original's last-slept time): hours since it slept are
  `world.GameHours - BedUsedHours`. Derived, not saved (0 after a load until it sleeps).
- **Bed occupants:** `world.Fixtures.Find(bedId)` (a character's bed is `CharacterCold.InWhat` while `InSomething` is `HeldState.Bed`) gives the
  bed `Fixture`: `Occupants` (read-only, entry order; an entry may be stale) and `Capacity` (its `max operators`, at least 1);
  `FixtureRegistry.Holds(table, bed, id)` tells whether one is still in it, `HeldCount` how many are, `IsFree` / `IsFreeFor` whether there is room.
  So a mod finds who else shares a double bed. Read only: entering and leaving go through `EnterBed` / `LeaveBed`. Engine API.
- **Items created:** a registered system implementing `IItemCreatedObserver` (`Meitou.Simulation.Items`) receives `Created(World, in
  ItemCreated)` for each item the world makes of an `ItemCreatedKind`: `Loot` (a camp's ground items, a town's artifacts for its buildings'
  containers), `Crafted` (a bench's finished item, `Character` the crafter), `ShopStock` (each unit and special item of a shop's fill, before
  it is stacked; `Squad` the shop's squad, -1 for a home stocked without one) and `SpawnEquipment` (a new character's kit and what it holds,
  once it is in the world); more kinds may come. `Place` (`ItemCreatedPlace`), `Site` and `Town` say where loot went: `Ground` (a camp's
  items, `Town` the camp's town site) or `Container` (a town artifact, told once it is in its stock box: `Site` the box's fixture id, `Town` the
  town's site index); other kinds are `None`, "" and -1. The observer may set the item's `ModTag` (units tagged apart do not stack), a `Loot`
  item's `Level` (its grade, e.g. a chance to lift it) and its own hashed state, and nothing else. Calls run serially in system order in the step that made the item. A throw disables the observer and enters the
  state hash. Without an observer nothing is walked. Engine API, not in the original.
- **Faction list:** `ArrangeFactionList(arrange)` arranges the Overview's Faction tab: `arrange` gets the rows the tab would show
  (`FactionListRow`: faction, name, the player's relation), sorted by name, and returns the rows to show, in order. It can reorder, rename
  (names go through the translation catalog like the tab's own), leave out, or add headings (faction -1: the name alone, no number or bar),
  for example to group factions under another. It runs on the host's thread whenever the tab is drawn, so it must not touch the world; mods chain in
  load order. A throw or a null is logged and that arranger is not called again.
- <a id="placement-rules"></a>**Placement rules:** `AddPlacementRule(rule)` changes where build mode lets the player place a building. `rule.Waive(ask, failure)` may
  lift one of the game's own reasons for refusing a ghost (`PlacementFailure`: inside only, too close to a building, uneven ground, a building
  not owned, and the rest), and the check goes on to its next step; the town block (`TooCloseToTown`) is never asked about, since
  the simulation applies it again on Confirm, nor is research. `rule.Refuse(ask)` may refuse a ghost the game allows, with the mod's own text as
  build mode's message (`PlacementFailure.RefusedByMod`). `PlacementAsk` gives the building's build data, the ghost's position, yaw and full 3D
  turn (`Rotation`, including slope or carrier tilt), its 2D footprint hull corners in world x and z (`Hull`, null while unknown), its 3D footprint
  boxes where it stands (`Boxes`, one per `BUILDING_PART` with `affects footprint` whose mesh bounds are known; empty when none), the building it
  stands in or on (null outdoors), the carrier whose floor it stands on (`Carrier`), the floor and whether it is a wall piece. A reason any mod
  lifts is lifted; a refusal by any mod stands. Asked on the host's thread for every ghost build mode shows (each frame it moves, each piece of a
  wall line, and the test channel's `build`), so it must be cheap and must not touch the world; with no rule registered neither `Hull` nor `Boxes`
  is built for rules and the check is unchanged. A rule that throws is logged and
  not asked again. What a lifted reason allows is the mod's to answer for: furniture placed outdoors stands with no parent building, and
  whatever reads indoors (rain on farms and rain collectors, lights, beds) treats it as outdoors. Engine API, not in the original.
- <a id="snap-sockets"></a>**Snap sockets:** a data field, no code: pieces made to stand edge to edge (walkways, wall panels, floor tiles, fences)
  join by themselves in build mode. A BUILDING's string `meitou snap sockets` lists its joining edges as `x,y,z,yaw[,joint]`, separated by `;`: a
  point in the record's own unscaled model space (the mesh file's axes, y up; the record's `scale` is applied), the turn in degrees that points out of
  the edge (0 along +Z, 90 along +X), and the joint's name. `meitou snap kit` names the joint of the entries that give none; an entry with neither (or
  only `+` or `-`) is left out. Two edges join when their joints have the same name, so mods that agree on a name fit each other's pieces; a name
  ending in `+` joins only the one ending in `-` (a plug and its socket). A straight wall 32 long is `16,0,0,90;-16,0,0,-90` with a kit name.
  - A ghost with sockets, brought near a free edge of a piece that stands (the player's own, or an ally's where building is permitted) or is queued,
    takes the place and turn at which the two edges meet, face to face at the same height, leaning as the other piece leans. The view ray picks the
    edge first (within 9 units, up to what the pointer rests on, so a raised edge can be pointed at), then the cursor (within 14 across the ground) or
    the ghost's own end (within 14, turned within 45 degrees of it), both only for edges less than 40 above or below; of the ends that could join, the
    one needing the least turn is taken, so turning the ghost chooses. An edge two pieces already share is passed over, and an edge where the piece
    would be refused gives way to the next.
  - It joins pieces in the same place only: on the terrain (there the level data's buildings too), on the same carrier, or on the same floor of the
    same building. Furniture the level data puts inside a town's house is not joined. A `links together` wall joins by its line and ignores its own
    sockets, though other pieces may join them.
  - Holding Shift, or the Meitou HUD's Precision switch, places freely. The gizmo's ground handle joins a moved piece when one of its own ends comes
    within reach while turned within 45 degrees of a free socket (no view-ray picking); its arrows and rings, the nudge keys and the `build` command
    never pull a piece to a joint, but let one stand at a joint it meets exactly.
  - Every placement rule still applies at the joint, with two differences: the pieces met at a joint may touch (their collision, footprint boxes, or
    farm plant box separated along the joint's outward axis or the host's up axis to within 0.25), and the joint's height stands, so ground too low or
    too high for the piece refuses it instead of moving it. The placed piece is an ordinary one: nothing of the joint is saved, and the original game
    ignores both fields.
  - To enter the fields in the construction set, add `meitou snap sockets: "" "Meitou: x,y,z,yaw[,joint]; ..."` and `meitou snap kit: "" "Meitou: the
    joint's name"` under `[BUILDING]` in the install's `fcs.def` (kept as the weapon fields below are). Runs each frame while a ghost with sockets is
    held; a building without them costs one count. Engine API, not in the original.
- **Combat moves:** `AddCombatMove(source)`: `source(world, id, tick)` answers a `CombatMove` (a `CombatTechnique` and its progress, 0 to
  1) or null, and the animation plays the first answer, in load order, as the character's technique (`CombatSystem.ModMove`);
  `CombatMove.Clip(animation, progress)` plays any ANIMATION clip instead, by record name (else string id), e.g. `medic` (the first-aid
  kneel) or `squat T` (the crouch), its time the progress times its length, as the crossbow's poses are. It is asked
  only when the game plays nothing of its own: not while the character attacks, blocks or dodges, is stunned or stumbling, holds a crossbow
  pose, is down, carried or getting up (as of the last finished tick). The move is animation only: it lands no blow, nobody blocks it, and
  the combat system may start its own swing over it at any tick. A technique the animation library has no clip for plays nothing. The
  source runs in the animation's parallel step for every stepping character, and the move enters the world: its layers are hashed and a
  relocating clip's root motion moves the character. So it must be cheap, thread-safe, read-only and deterministic: answer from state the
  tick has already settled (its own system's serial step, the last finished tick), never from call order or caches that change the answer,
  and never call `ModMove` itself. A throw, a move without a technique or animation, or a progress that is not finite is a fault: logged
  once with the mod id; the source still answers for the rest of that tick and answers nothing in that world from the next tick on, and the
  fault enters the state hash. The clip path is **Observed** by a scratch program (answer, clamp, fault, hash), not seen in the game.
  `CombatSystem.ModMoveBlockOf(world, id)` says whether the game keeps a move off the character now (`ModMoveBlock`: `None` (a move plays),
  `Gone`, `Attacking`, `Reacting` (block, dodge, hit), `RangedPose`, `Carried`, `GettingUp`, `Down`, `Stumbling`, `Stunned`), by the
  animation's own tests on the last finished tick; read only, any phase. A mod whose clip stands for work (a repair) polls it from its
  system and cancels the work when it is not `None`: the game replaced the clip or cut it short. Another mod's earlier answer is not told.
  Engine API, not yet checked in a running world.
- **Dialogue codes:** `AddDialogueCondition(code, handler)` and `AddDialogueEffect(code, handler)`, named from FCS data in a
  DIALOG_ACTION's `condition name` / `action name`. A condition gets `DialogueCheck` (world, speaker, the subject `who` picked, the
  condition, its DIALOG_ACTION's `tag` included) with `Matches(bool)` and `Compare(double)` that apply the vanilla value and `compare by` rules; it only reads (it also runs
  for interface previews). An effect gets `DialogueAct` (world, speaker, target, effect) in a serial step. An unregistered condition
  passes and an unregistered effect does nothing, as an unknown vanilla code ([conditions](game/dialogue.md#conditions)). A handler that throws is logged once with the mod id and code; that call computes
  "no" / does nothing more, and the handler is still asked later (the interface asks conditions too, so a drop would depend on what it asked).
- **World states:** `AddWorldState(record)` claims a WORLD_EVENT_STATE of the merged data (`ModWorldState`, `src/Meitou.Simulation/Factions`; a
  record of another type, or one the mod claimed already, refuses the mod, and so loses all its registrations, not only the claim). The mod's
  system sets its value in a world with `state.Set(world, bool)` through the handle `AddWorldState` returned, in a serial phase (or
  `IWorldReady`), drops it with `Clear(world)` and reads it with `Value(world)` (null: none set). Several mods may claim one state: each sets
  its own value, and the state answers with the value of the latest of them in load order that has one set (as a later data mod overrides an
  earlier one); one that clears its value lets an earlier one's answer again. `Answer(world)` is what the readers get (null: the record's
  conditions answer). Both are read only in the tick's serial phases (interface code reads a copy the system publishes). Only that handle sets
  values: one made any other way (its constructor, another mod's record) sets nothing and logs once. While a value is set, every reader of the
  state in a world with the population gets it in place of the record's conditions: dialogue lines' world states, SQUAD_TEMPLATE and spawn-list
  `world state` gates (`SpawnPlatoon` too), TOWN `override town` candidates, FACTION_CAMPAIGN triggers and nests ([world
  states](game/factions-squads-towns.md#relations-and-world-states)), from the population's next refresh of the states: that tick's slow-world
  step when the setting system runs before the population's, otherwise the next tick's (`SystemAnchor.End` is after it). It changes decisions
  made from then on; one already made stays: a nest laid out (nests are laid once per world), a town already replaced by an override, a squad
  already spawned, a campaign already started, and a new game's starting squads, planned before `IWorldReady`. Without a value, and wherever the
  mod does not run (refused, removed, or the original game reading the same data), the record's own conditions answer again, for decisions made
  from then on. Meitou answers a record without conditions as holding and one with a contradiction (`NPC is` and `NPC is NOT` the same CHARACTER
  at the same state) as never holding, which is how a data author makes a state that stays off without the code; this follows from the original's
  rule (**Observed** by code there) but was not tested in the original. Several states combine as the readers' lists already AND their entries.
  The base game's own states may be claimed. While the mod has a value set, the original's content that tests the state (its dialogue, squads,
  town overrides, campaigns, nests) follows the mod, and what it decides then is written into the save like any other decision: a town
  replaced by its override stays replaced (in the save's town replacements), squads it spawned and campaigns it started stay, after the mod
  is removed and when the original game loads that save. Setting a story state is therefore a change to the player's world, not a preview.
  Values live in `World.ModStatesOrNull` (read-only; made at the first value), enter the state hash while any is set, and are saved in the
  mod's sidecar under the entry `meitou world states` ([save](formats/save.md#mod-data)), which no mod system may be named. At a load they
  are restored after the mod's own systems' `IModSaveData.Read` (which sees none of its mod's values yet; an earlier mod's are already back)
  and before `IWorldReady`; a value of a state the mod no longer claims is dropped. Claiming changes nothing else in the mod's sidecar: it is
  written as a mod's file without claims is (the present systems' entries, or, when the mod has no saveable system in this world or a
  system's write fails, the earlier entries of the systems it still registers), plus the states' entry. Without claimed states nothing is
  made, hashed or saved. Engine API, not in the original. A dialogue line can also test a mod's own value directly through a condition code
  (`AddDialogueCondition`).
- **Record types:** `AddRecordType(type, name)` claims a number (not a vanilla `itemType`); `Records(type)` lists the merged records.
- **Equipment slots:** `AddEquipmentSlot(new ModSlot(section, fcsSlot, width, height, x, y))` (`ModSlots`, `src/Meitou.Simulation/Items`) adds
  an inventory section that takes the ARMOUR and ITEM records whose FCS `slot` is `fcsSlot`, so the items stay a data mod. `fcsSlot` is 4, 10
  (ATTACH_GLOVES), 11 (ATTACH_NECK) or 15 and up; the others map to vanilla sections. A vanilla section name, a name or `slot` another slot
  took, or a size outside 1 to 20 cells refuses the mod. The slot holds one item, is worn gear everywhere a vanilla clothing slot is (armour
  stats, look, trade, looting, locks), and shows in the character and loot windows as a copy of the belt slot at (`x`, `y`) layout pixels
  (UI scale 1) from the window's top-left corner, clipped to the window: the mod picks a free spot; the window does not grow. Animals get none.
  Saves keep the section name ([save](formats/save.md#compatibility-exceptions)). Races' `no hats`-style closing never applies.
  Init options: `MaxItems` (1 to its cells, default 1) above 1 makes it hold that many items, each at its footprint in the slot's cells as
  the weapon sections do, one unit each. `Secondary = true` makes it a second section for `fcsSlot`'s items, any slot but 0, 7 and 12 (the
  game's hat 3 and belt 14 too, several secondaries per slot allowed): it takes them only by an explicit move (drag, loot window) and the game
  never puts an item there itself (equipping, picking up, an NPC's kit go to the slot's own section). `RollFromClothing = true`: a generated
  character rolls one more ARMOUR of `fcsSlot` from its CHARACTER `clothing` list after the game's slots (mod slots in registration order),
  as the game rolls a clothing slot, worn in this section; without such a slot the rolls are the game's. `Label` (text, translated as the
  game's) draws a caption over the slot as the game's own slots have ("BELT"): a copy of the belt's caption (`lbBelt`), as far above the
  slot as the belt's is above the belt and centred on it; none without a label or in a layout without `lbBelt`. Engine API, not in the original.
- **Layout replacements:** `AddLayoutReplacement(layout, file)` on `ModContext` (`ModLayouts`, `src/Meitou.Game/Ui`) makes the interface read
  its MyGUI layout `layout` (a file name such as `Kenshi_InventoryCharacterWindow.layout`; `.layout` may be left out) from `file` (an existing
  `.layout`, relative to the mod's folder or full) wherever it loads it (screens, HUD, row layouts), for the process. One mod per layout, the
  first in load order; a later one's is logged and left out. A mod slot whose section names a widget of the character window takes that
  widget's place (its corner; the slot keeps its cell size) instead of its `X`/`Y`. The layout must keep the widgets the game binds by name;
  missing ones behave as in a UI mod's layout. Engine API, not in the original. Not seen in a running game.
- **Wear rules:** `AddWearRule((item, race, animal) => bool)` (`WearRules`, `src/Meitou.Data/Gameplay`) answers "may a wearer of this race
  wear this item?" with the item's record id, the wearer's RACE id and whether it is an animal, after the item's own `races` / `races exclude`
  lists pass (while a full rule, below, is registered, before them as well, so such a rule must answer for any item) ([RaceLimiter](game/ui-screens.md#6-inventory-trade-dialogue-build)). False refuses the item wherever those lists are checked:
  equipping (an NPC drawing a weapon, picking up, scavenging, a purchase worn at once), wearing a bag, dragging or moving an item into a slot
  (trade included), the worn clothing and armour of a loaded save, and the clothing, armour, backpack and robot limbs a generated character
  rolls. A generated character's weapons, a loaded save's back and hip weapons and a quick move's bag or prosthetic are checked against
  neither. Weapon slots, bags and mod slots are asked too, so a rule meant for clothing checks the item's type (`ctx.Data`); no item record
  changes, so it works with other mods' gear. It may run on any thread: quick, no world state, the same answer for the same arguments. A
  throw counts as yes and is logged once; with no rule the race lists alone decide.
  The full form, `AddWearRule(ask => answer)` (`WearCheck`), is told more and can also allow. `WearAsk` holds the `Item`, the wearer's `Race`
  and `Animal`, the `Section` it would be worn in (`head`, `shirt`, `boots`, `armour`, `legs`, `belt`, `back`, `hip`, `backpack_attach`, a
  limb or mod section, `main` or `backpack_content` for a grid; "" when the check is for no one section), the `CharacterRecord` it was made
  from, its lasting id value `Character`, its `Faction` (a position in the world's faction list) and `Player`. A character being generated
  has no lasting id and faction -1. A saved item is checked as its character loads, with all of these; an item no rule then lets back into
  its worn section is auto-added, and lost if no grid has room, as an item the race lists refuse. It answers `WearAnswer.Allow`, `Refuse` or `NoOpinion`: a refusal
  from any rule (either form) wins; otherwise an allow lets the item on past the item's race lists and past a race's `no hats`, `no shirts`
  or `no shoes` (the boots section of a character with neither original leg stays closed); otherwise the game decides as without it. While
  any full rule is registered, a section closed only by the race is shown open in the inventory, each item being checked as it goes in; it
  keeps an allowed item when the section is emptied (a leg severed, the new game's editor closing), and a generated character rolls the
  slot from the items a rule allows there. The same thread and determinism rules apply, the same ask getting the same answer; a throw counts
  as no opinion and is logged once. The asks come at equip, move, scavenge, save-load and character-generation time and, on the
  interface's thread, every frame while the player drags an item over a character's inventory, never per tick; with no full rule every
  place takes the path it had before. Engine API, not in the original.
- **Character editor rows:** `AddEditorRows(context => rows)` (`ModLooks`, `src/Meitou.Data/Characters`) adds rows to the character editor's
  tabs, after the game's own, in registration order (mods in load order), in both interfaces. The source is asked on the interface's thread for
  the character shown (`LookRowContext`: its `Race`, `Female`, the `Look` record being edited, read only, and `Creation`, true in a new game's
  creation, false for a surgeon's, recruit's or bought slave's edit), again whenever the look changes, so it answers per race, sex, head or the
  mod's own other rows: none leaves that character's editor as it was. A `LookRow` is one of:
  - `LookRow.Slider(tab, key, caption, min, max, default)`: a whole number (an int).
  - `LookRow.Choice(tab, key, caption, choices, default)`: a list of captions, its index kept (an int).
  - `LookRow.Pick(tab, key, caption, choices, defaultId)`: a list of `LookChoice(Id, Caption) { Unavailable, Description }`, the choice's id kept
    (a string), so a pick stays the same choice when the list changes (a list made from data packs). A choice with an `Unavailable` reason is
    greyed, the arrows and the wheel step over it and a pick of it is refused; a look that already has it keeps it, shown greyed. The
    `Description` and the reason are the row's tooltip and the choice's in the list of all choices. An id the list no longer has is kept until
    the player picks again and is shown by its id.
  - `LookRow.Toggle(tab, key, caption, default)`: a switch, 1 or 0 (an int).
  - `LookRow.Colour(tab, key, caption, hue, saturation, brightness)` (each 0..1): three sliders as the hair colour (a vec3 of hue, saturation and
    brightness).
  - `LookRow.Header(tab, caption)` and `LookRow.Text(tab, text)`: a heading and a line of text; they keep no value and need no key.

  In the classic interface a slider, a list or pick and a colour are the game's `Kenshi_Slider`, `Kenshi_ListSlider` and `Kenshi_MultiSlider`, a
  switch a list's name box beside the editor's own `Kenshi_TickButton1` (the CLOTHES switch), a heading a `Kenshi_TextboxPaintedText` line in
  capitals as the window's RACE caption, a line of text `Kenshi_TextboxStandardText`; the Meitou interface draws them with its own rows and
  lists a pick's choices, with search, in its grid. A value lives on the look record (CHARACTER_APPEARANCE) under `mod id:key`
  (`ModLooks.KeyOf`). No other code reads those keys, and the editor's CONFIRM (`EditCharacter`), the save and EXPORT carry every key of the
  record, so the value is kept with the character with no save data of the mod's own; a row the source stops returning (another race, an
  unknown head) keeps its value on the record. A row's `Scope` (`with { Scope = LookRowScope.Character }`) says whose the value is:
  - `Look` (the default), as the game's own rows: each race and gender shown in the editor keeps its own (back to one shown before, the value is
    the one it had there; one shown for the first time starts at the row's default), RESET puts the row back at its default (a pick whose default
    cannot be picked at its first choice that can) and IMPORT takes the body file's.
  - `Character`: a background, a voice, a trait. The value stays as it is through a change of race, subrace or gender, RESET and IMPORT, for
    every row of that scope shown for the character since the editor opened; a colour of a row not shown since then also stays.

  Read a value with `ModLooks.Int(look, modId, key, fallback)`, `ModLooks.Id` (a pick's id), `ModLooks.Hsb` or `ModLooks.Rgb` (null when the
  look has none) from a look record, e.g. `cold.Appearance?.Loadout?.Appearance.Record`. Availability is a help in the editor only: a roll, a
  body file, an older save or another player's edit can still bring a choice the mod's rules refuse, so a mod checks its rules where it reads the
  value. A source that throws, or answers a row without a caption, with a key that is empty (but on a heading or text line), repeated or not
  letters, digits, spaces, `-`, `_` and `.`, a slider whose `min` is above its `max`, a list or pick without choices, a pick choice without an
  id or caption, an id twice or a default outside the row's range or choices, is logged once and asked no more for the session.
  `AddLookRoll(context => ...)` writes a mod's values on a look: every generated character's, after the game's rolls (`LookRollContext`:
  `Look`, `Race`, `Female`, the `Character` record, `Faction`, `FromBodyFile` for a unique character's own body file), and the editor's
  RANDOMISE (`Tab`, the tab rolled, null for RANDOMISE ALL; `InEditor`). It writes only through `Set(key, value)`, `SetColour(key, hsb)` and
  `SetId(key, id)` (its own keys; a null or empty id removes the choice) and draws only from its `Random`, a sequence of its own made from the look's seed and the mod's id, so the
  game's rolls and every other mod's stay as they are. Generation runs in the tick and on worker threads, so a roll must be quick, read no world state and write
  the same values for the same arguments; a throw keeps what it wrote and is logged once. A character generated before the mod was added has
  no value: read it with a fallback. Without a source or roll the editor and the generator are as before. Engine API, not in the original.
- **Look extras:** `AddLookExtras(context => extras)` (`ModLooks`, `src/Meitou.Data/Characters`) adds to how people are drawn. The source is
  asked each time a person's look is built (`CharacterAppearance.Build`: in the world, the editor's previews, a loaded save; not animals), with
  `LookExtrasContext`: the `Look` record (read only, so a value from the mod's editor rows is at hand), `Race`, `Female`, the `Head` drawn and the
  `Worn` ARMOUR records. It answers null, or `LookExtras` with `PoseWeights` (shape keys by pose name, set over the look's own; 0 takes one off),
  `Tints`, `Decals`, `Body`, `Bulges` (bind-space `LookBulge` lists drawn live in the world, portraits and character editor previews) and
  `HiddenRegions`
  ([hidden body regions](characters.md#hidden-body-regions), added to the worn items' and every other mod's).
  A `LookBody(Mesh) { Texture, Normal, Mask, PartMap }` is drawn in place of the race's body (FCS paths found as a race's own; null: none; the
  race's strong and skinny normal maps are left out, being made for its mesh), so an editor row can offer body types within one race; the last
  mod that names one wins. A `LookTint` lays a colour over a disk of the skin: on `LookArea.Body` or `LookArea.Head` (the HEAD's
  `texture map`), centred at `Centre` (0..1 across and down the texture image), `Radius` a fraction of its width; the texel keeps its
  brightness (its largest channel) and takes the `Colour`'s hue and
  saturation by `Strength`, fading over the outer `Softness` of the radius and above `MaxLightness`; `Side` (`Both`, `Left`, `Right`: the
  character's own, by the side of the mesh) limits it to one half, as both eyes share one patch of the head texture. A `LookDecal(Area, Texture)`
  lays an image over the skin (a tattoo, scar or mark): `Texture` an FCS path found as a race's own, covering the whole of `Area`'s texture (body,
  or the HEAD's `texture map`) whatever its size, so a mark is painted where it goes on that texture's layout; its alpha is the coverage, by
  `Strength` (0..1). `Blend` `Multiply` (default) multiplies the skin by the image's colour (ink: the skin's detail and tone show through, white
  leaves it), `Over` lays the colour on (a mark lighter than the skin). Images are laid after the skin tone and the tints, each over the ones
  before, under worn clothing; one streaming in is left out until resident. Every mod's extras are merged in registration order (pose weights
  set over one another, `Bulges` concatenated in registration order with zero-push entries skipped), at most `ModLooks.MaxTints` (4) tints and
  `ModLooks.MaxDecals` (4) images a look. The renderer reads them when it builds the look (on load, equipment change or an editor step, throttled to
  at most every 0.12 s while a slider is dragged), so they cost nothing per frame once settled: the body's material gets a companion record in the
  material table with the tints and images (`CharacterLookTints`), the shaders get their code only when a source is registered, and `Bulges` are baked
  once on the GPU (`CharacterBulgeArena`) with editor slider glides reusing a scratch ring. A look is built again whenever it changes (an editor
  change, equipment, a load), so a source answers from the look alone. It may run on any thread: quick, no world state, the same answer for the
  same arguments; a throw, a pose weight that is not a number, a body without a mesh, an invalid bulge (`LookBulge.Problem()`), a tint out of
  its ranges or an image without a file or out of its ranges adds nothing to that look and is logged once. Engine API, not in the original.
  **Verified** by `LookDecalTests` (merge order and caps, refusals, the companion record) and `LookDecalShaderTests` (the colour program with
  the images compiles, with the texture feedback, and translates to Metal; none of it without a source).
- <a id="look-bulges"></a>**Look bulges:** in `Initialize`, `context.AddLookBulges()` returns the mod's own layer (`ModLookBulges`,
  `src/Meitou.Simulation`; only from there); a mod may add several (muscle, weight). In a serial phase its systems call `layer.Set(cold, bulges)`
  with a list of `LookBulge(Bone, Offset, Radius, Push) { Direction, Stretch, AlongBone }` (`src/Meitou.Data/Characters`), `layer.Clear(cold)`
  to take them off (null or `[]` too), and `layer.Of(cold)` to read them back. Set copies the list and ignores the same list again; a bulge
  without a bone throws, and one that can move nothing (`LookBulge.Problem()`: a value not a number, a radius or stretch not positive, a
  direction neither zero nor at least 1e-6 long) is left out and logged once per mod. The drawn look combines every layer in load order, each
  layer's bulges in its own order, so mods never undo each other's.
  - `layer.SetStrength(cold, s)` multiplies each push of the layer by `s` (default 1; 0 draws none; negative turns the pushes around), read back
    by `StrengthOf`; set the shapes once and grow them by strength. `layer.Steps = n` rounds strengths to 1/n, so a growing strength rebuilds
    the look only at each step.
  - `layer.HideableInEditor = true` (default `false`; set in `Initialize` after `AddLookBulges`) marks a simulation layer as hideable in the
    character editor preview. By default the editor preview keeps every live simulation layer on top of the draft's editable base shape
    (`LookExtras.Bulges`) from opening onward and while sliders move, in creation and in-play edits alike. When at least one drawn layer on the
    shown character has `HideableInEditor = true`, both editor interfaces (Faithful MyGUI and native Meitou UI) show one built-in `SHAPES`
    toggle beside `CLOTHES`; turning it off hides only the hideable layers in the preview (leaving base `LookExtras.Bulges` and non-hideable
    simulation layers intact in load order). Preview only: never saved with the character and never changes the world. When no layer on the shown
    character sets it, the toggle stays hidden and the editor renders and costs the same as without it. Checked once per drawn snapshot publish
    when a layer changes (`CharacterBulges.Draw`, zero extra allocation when unused) and via a null check per editor frame (`HasHideableBulges`).
  - Each bulge is centred `Offset` from `Bone`'s bind position and reaches `Radius`, scaled by `Stretch` per axis (default (1, 1, 1), a ball; a
    longer axis makes an ellipsoid). Its axes are the model's (+Y up, +Z forward), or with `AlongBone` the bone's own as it lies in the bind
    pose, so one ellipsoid follows an arm bone on any race's skeleton. `Direction` (default +Z) picks the side it moves: a vertex moves along
    its ray from the centre by `Push` times its facing (the cosine to `Direction`, none behind) times (1 - t)², t its share of the reach;
    exactly zero moves every side alike.
  - Positive `Push` moves the surface out, negative draws it in; either is capped at 0.45 of the shortest reach. Inward moves also shrink to
    nothing at the centre, so the deepest pull is about 0.13 of the reach (a third of the way out) against 0.45 at the centre outward.
  - Along every ray from the centre the new distance grows with the old, so the body and every part worn on the shared skeleton keep their
    order point by point, and clip far less than moving them apart would. It is not a guarantee between meshes: a triangle is flat between
    its vertices, so a dense body can still poke through a coarse garment whose vertices lie outside the reach. Parts on a bone (weapons,
    hats on the head bone) keep their shape. Normals follow the surface.
  - The snapshot publishes the combined `CharacterAppearance.Bulges`, prepending the base look's `LookExtras.Bulges` ahead of every simulation
    layer in load order (`CharacterBulges.Draw`), and `CharacterAppearance.WithoutHat` keeps them so Hide Hats never drops body shapes. In the
    character editor (creation and Plastic Surgeon alike), the preview keeps live simulation layers on top of the draft's editable
    `LookExtras.Bulges` by default, with the optional built-in `SHAPES` toggle hiding only `HideableInEditor` layers in the preview. Frequency:
    `AddLookExtras` runs only when a look builds (load, equipment change, or editor step), while `AddLookBulges` layers are read on snapshot
    publish when a layer changes; the GPU bakes deltas once per unique bulge set (`CharacterBulgeArena`, bounded and LRU-evicted, zero allocation
    when unused) instead of rebuilding meshes on the processor, though changing simulation layers in steps rather than every tick still avoids
    unnecessary cache churn. Once a mod's tick system faults in a world, its simulation layers are no longer drawn there (base
    `LookExtras.Bulges` remain). `cold.LookBulgeLayers` lists each simulation layer on a character (mod, bulges, strength, drawn) for
    diagnostics. Display only: not hashed or saved; set simulation layers again after a load (editor slider keys live on the look record). Engine
    API, not in the original.
  - **Verified** by `OgreMeshBulgeTests` and `CharacterBulgeGpuTests` (order kept out and in, all round, stretched and along a bone, normals,
    falloff, `LookExtras.Bulges` merge and validation, prepending ahead of simulation layers, `HideableInEditor` preview filtering, `WithoutHat`
    preservation, faulted mods, GPU position/normal parity against `OgreMeshBulge` on real Kenshi meshes including folded face morphs, Metal MSL
    translation, bounded arena eviction and zero-growth editor scratch ring).
- <a id="hidden-body-regions"></a>**Hidden body regions:** in `Initialize`, `context.AddBodyHide()` returns the mod's own layer (`ModBodyHide`,
  `src/Meitou.Simulation`; only from there); a mod may add several. In a serial phase its systems call `layer.Set(cold, regions)` with
  `BodyRegions` flags (`src/Meitou.Data/Characters`; regions and groups as [characters](characters.md#hidden-body-regions) names them),
  `layer.Of(cold)` to read them back. `layer.Show(cold, regions)` shows regions whatever hides them (an open visor, rolled-up sleeves while the
  item stays worn) and `layer.ShownOf(cold)` reads it; `layer.Clear(cold)` takes off both. Drawn hidden = (worn items' `hide body` | look extras'
  `HiddenRegions` | every layer's hide) & ~(every layer's show): hides from different mods add up and never undo each other's, and a show from any
  mod beats a hide from any source. A show brings back only the body's vertices: the worn item stays drawn, and hair or a beard the look left out
  under a head-hiding item stays out; a head hidden by a layer alone also hides the hair and beard, unless a layer shows it. The snapshot
  publishes both combined masks (`CharacterSnapshot.HiddenRegions` and `ShownRegions`, replicated) and the renderer reads them each frame: a change
  builds nothing again, and a character without a layer costs nothing. Once a mod's tick system faults in a world, its layers
  are no longer drawn there. Display only: hits, coverage and armour are unchanged; not hashed or saved, so set layers again after a load
  (`IWorldReady`). **Verified** by `BodyHideTests` (names and groups, worn items and look extras adding up, a throwing source left out, layers
  adding up, a show beating a worn item's region and other layers' hides, faulted mods' hides and shows left out, replication of both masks) and `BodyRegionTests`. Engine API, not in the original.
- **Medical meters:** `AddMedicalMeter(label)` returns a `ModMeter` (`ModMeters`, `src/Meitou.Simulation/Bodies`): a bar on the medical panel after
  Hunger, in registration order. The mod's system sets a character's `MeterReading(Green, Value) { Yellow, Red, Arrows, Tooltip }` in the tick with
  `meter.Set(cold, reading)` (the character's own partition in a parallel phase) and hides it with `Clear`; layers are width fractions clamped to
  0..1, drawn as a part's green, yellow and red. A selected or inspected character's readings are published with the snapshot; not saved, not
  hashed, read by no system, so the mod keeps its value (`IModSaveData`) and sets the reading again after a load. The layout has nine rows,
  which a human fills; each meter adds a copy of the ninth, and more than nine rows share the nine rows' height. A character with more rows than
  the bars (a race of more parts) scrolls through them with the wheel ([medical panel](game/ui-screens.md)). A label another meter has
  (case-insensitive), one over 32 characters or a fifth meter of all mods together refuses the mod. A building's rows never show meters.
- **Task bars:** `cold.ModTaskBar = new TaskBar(caption, progress)` shows the floating bar the game draws over a character picking a lock, with
  the mod's caption (a message of the game's catalog shows translated, as the game's own; any other as given) and its fill (0..1, clamped; not a
  finite number shows empty), over any character within the name tags' range (another character's only while it is drawn); null removes it. It
  wins over the game's own bars (lockpicking, cutting, training) while set. One bar per character: the last system to set it in the tick wins,
  so a mod clears only its own (`if (cold.ModTaskBar == mine) cold.ModTaskBar = null;`). Set it in the tick from the mod's own system (the
  character's own partition in a parallel phase). Display only: not saved, not hashed, read by no system, so the mod keeps its progress and sets
  the bar again after a load. A carried character shows no bar.
- **Skills:** `AddSkill(new ModSkill(id, label, column) { Description, Affects, Training, Start, Group })` (`ModSkills`,
  `src/Meitou.Simulation/Bodies`) lists the skill at the foot of a stats-window column (`SkillColumn`: Weapons, Combat, Thievery, Sciences, under that column's last heading)
  with its whole level. A `Group` (at most 32 characters) lists it under a heading of its own, `-Group-`, after the column's ungrouped skills,
  with the column's other skills of that group from any mod (case-insensitive); the heading takes a line (`ModSkills.Listed`, `Lines`).
  A click on a skill shows the description pane with the mod's lines and the next-level bar. The mod's systems read `skill.Level(stats)`
  (`Start`, default 1, until set), `Set` it, or `Gain(stats, amount)` on the game's curve (`CharacterStats.CoreGain`, no race multiplier;
  the experience filters are asked, Experience above) in
  the tick: a character's own in its partition of a parallel phase, another's only outside the parallel phases; the
  game's own actions train it only through a weapon that names it (Weapon types, below). Once added it has a stat number
  (`skill.Stat`, `ModSkills.FirstStat` 1000 up in registration order, so it follows the load order: keep the id, never the number), under which
  `CharacterStats`' indexer, `Stored` and `Gain` read, set and train it; stat modifiers do not apply to it. Levels live in
  `CharacterStats.ModSkills`, enter the state hash once one is set, and are saved in the character's STATS record
  ([save](formats/save.md#compatibility-exceptions)). A column shows 18 lines; past its 14 the rows share its height, and past 18 the wheel over
  the column scrolls it a line a step, with `^` and `v` while lines are hidden above or below (the game's rows take 7, 10, 8 and 13). A bad
  id (1 to 48 letters, digits, `_`, `.`, `-`), an id another skill has (case-insensitive), or a label or group over 32 characters refuses the
  mod. Not shown in the HUD's stat lines.
- **Weapon types:** data alone already makes a new weapon that borrows a class's behaviour: WEAPON `skill category` picks the skill it trains and
  uses and its attacks, blocks and dodges, and `skill category animation override` the class whose stance, guard and idle clips it plays (a rapier
  training Sabres and standing like a katana; nine base weapons do this); `length` sets its reach (a technique strikes from `attack distance` + half
  the length), `cut`, `blunt` and `pierce damage multiplier` its damage split, beside its bleed, armour penetration, indoors, weight and kind and
  race multipliers; new COMBAT_TECHNIQUE records with a class's flags give that class new attacks, their clips found by name in the ANIMATION_FILEs
  races link ([animation](animation.md#animation-files)); a RACE's `fists lv1` names the WEAPON its fists are (still Martial Arts); and a firearm is
  a CROSSBOW record with its own meshes, `ammo` item, `reload anim`, `num shots` and pierce damage (it trains Crossbows and is named a crossbow).
  A weapon of its own skill takes a code mod: WEAPON `meitou skill` (Meitou only, trimmed) names a skill added with `AddSkill` by its id, whichever
  mod added it, and the weapon then uses and trains that skill wherever a weapon uses its category's: the blow's damage, the techniques' `min skill`
  and `max skill`, executions and door bashing, the HUD's Current Skill line (the skill's label) and damage figure, and the weapon skill's share of
  combat experience (hits, glancing hits, blocks; the race's weapons entry as for any weapon skill), with no injury multiplier, as the game's weapon
  skills in those reads; the item tooltip's class line is the label and "class". Its attacks, stance and two-arm rule still follow its `skill
  category` and override, and attack and defence are Melee Attack and Melee Defence as for any weapon. A weapon of `skill category` 5 ignores the
  field: it fights as fists, whose rating, blow and experience are Martial Arts' with no weapon skill to replace, and its tooltip names no class. A
  character's level starts at the skill's `Start` until the mod sets it, NPCs' and animals' too (an animal's natural weapon naming a skill fights at
  that level, so set it). A name no running mod added (the mod removed, or a misspelled id) leaves the category's skill, as the original game, which
  loads the field as any other, does, and the load log says so once per id (`warning   weapon skill '<id>'`).
  A class with attacks of its own needs no code: WEAPON and COMBAT_TECHNIQUE `meitou class` (Meitou only, trimmed, case ignored) put the weapons and
  techniques of one name in a class, whose weapons pick their attacks, blocks and dodges from its techniques alone, as a creature's weapon does from
  its own (`WeaponClassNames`; the class's number is internal, from 1000000 up). Every mod naming a class shares it, so prefix the name with the
  mod's id (`mymod.whip`), as skill ids. Defence works as for any weapon: one that can block never dodges, so a class's dodges serve only its
  weapons with `can block` off (and fist-category ones), and a block stops only blows of its own direction, so a class that blocks needs one per
  direction (the stock sets have six: up, left, right, thrust, up rear, right rear). When no class attack fits the moment (the target beyond every
  class attack's reach, the skill outside their `min skill` and `max skill`, the wrong posture, a needed limb out), a person throws an unarmed one
  at its Martial Arts, as the original does for any weapon ([combat](game/combat.md#attack-technique-choice)), and it walks in only as close as the
  longest reach it had: give a class an attack reaching as far as the unarmed ones (`attack distance` 13 or more; every stock class has "heavy
  downcut v2" at 25) and ground attacks (`is prone`), or its wielders mix in kicks and punches. Blocks and dodges have no fallback, so a class with
  none of its own neither blocks nor dodges, but a stumble break-out with no stumble dodge of the class takes those of the weapon's own `skill
  category` (base data: "Dodge back fly" and "Dodge back (copy for stumble)", flagged for the six skill classes and Unarmed; a base category of 6, 7
  or 9 and up has none). The load log warns (`warning weapon class '<name>'`) of a class named only by techniques, only by weapons, or with no
  attack technique, which is usually a misspelled name. The technique's clip is found by name as any person's technique's; keep its `animal` at 0 (9
  and up files its clip among the animals'). Classes are made for people's weapons: an animal whose natural weapon names one picks from it too, and
  plays a clip only if its skeleton has one of that name; a race's `fists lv1` naming one is not used (fists are not a weapon in hand). Everything
  else (skill, stance, two-arm rule, the Current Skill line) follows the weapon's `skill category`, its override and `meitou skill`. Leave the
  techniques' weapon flags off: the original game, and Meitou without the class, read the weapon as its `skill category` and the techniques fit no
  weapon then.
  To enter the fields in the construction set, add `meitou skill: "" "A code mod's skill this weapon uses"` and `meitou class: "" "Weapon class"`
  under `[WEAPON]` and `meitou class: "" "Weapon class"` under `[COMBAT_TECHNIQUE]` in the install's `fcs.def`. Steam's file check and game updates
  put back the stock `fcs.def` and so remove the lines (add them again). The editor keeps a field `fcs.def` does not declare through a load and a
  save, so a record keeps its fields when someone without the lines saves it, unless its Cleanup window's "Remove deprecated fields" is run ([FCS
  data](formats/fcs-mod.md#editor-and-undeclared-fields)). Without the editor, write the records with `FcsWriter` (`src/Meitou.Data/Fcs`).
- **Limb surgery:** `LimbSurgery` (`Meitou.Simulation.Bodies`) takes limbs off and fits prosthetics on purpose, with everything the game's own cut or
  fitting does besides (look, closed boots, a lost leg's knock-out, the lost-limb line). A limb is named by its slot (0 left arm, 1 right arm, 2 left
  leg, 3 right leg). `Amputate(world, context.Population, patient, limbSlot, how)` cuts off an original or crushed limb, of the dead too; `how`
  (`LimbAmputation`, the game's cut by default) sets `By` (who cuts), `BloodLoss` (default the game's roll, 5 to 30), `Bleeding` (share of the
  game's wound, 0 none), `TreatedStump` (left bandaged), `DropLimb`, `Experience` (toughness) and `Cause`. `Detach(world, patient, limbSlot, out
  limb, by)` takes a prosthetic off without blood loss and hands its item over to place; `Fit(world, population, patient, limb)` fits one, taken out
  of its inventory first, on a stump. False when refused, with nothing changed. Limb observers are told `LimbCause.Surgery` and `By`. Who may
  operate, where, at what skill and for how long is the mod's. Serial phases only. Engine API, not in the original. **Verified** by
  `LimbSurgeryTests`.
- **Character refresh:** `CharacterRefresh.Refresh(context.Population, cold, kind)` (`Meitou.Simulation.Bodies`) makes a character's derived
  state again after a mod changed what it is made from: `CharacterRefreshKind.Equipment` the fighter from the inventory (guard and encumbrance
  kept), the drawn weapon following the new kit, the worn gear's colours and the look, as every engine path that moves worn items does (a
  piece broken, taken off or put on by a mod); `Look` the look alone. Serial phases only (a system's `Inputs` or serial step, `IWorldReady`). A
  character without an inventory is left as it is. Engine API.
- **Bone anchors:** `CharacterCold.DrawAnchor = new DrawAnchor(carrier, bone, offset, rotation)` draws a character on another's named bone
  as the renderer poses the carrier in the drawn frame (a rider on a mount; the rule and its limits:
  [character-renderer](character-renderer.md#bone-anchors-meitou-engine-choice)); null removes it. Set it in the tick from the mod's own
  system (the character's own partition in a parallel phase); it reaches the host with the snapshot it was set in, so no render-thread
  code is needed. Display only: not saved, not hashed, read by no system, so set it again after a load and keep the character's simulated
  position at its carrier's (that position culls it, and draws it while the carrier is not drawn or lacks the bone). The vanilla shoulder
  carry overrides it while the character is carried.
- **Bone meshes:** `cold.SetBoneMesh(new BoneMesh(key, mesh, bone, offset, rotation))` hangs a rigid mesh on the character's named bone (a saddle
  on a mount) as the renderer poses it in the drawn frame, its origin moved by `offset` and turned by `rotation` in the bone's frame, offset and
  mesh scaled with the character; `RemoveBoneMesh(key)` takes it off, and a second `SetBoneMesh` with the key replaces it, so several mods share a
  character. The look and worn gear stay as they are (an animal keeps its bag). `mesh` is a file name found as a record's mesh is (the install and
  the mods' folders, by bare name), drawn with its own material as a loose mesh: no shadow, no outline or picking
  ([character-renderer](character-renderer.md#bone-anchors-meitou-engine-choice)). Set it in the tick from the mod's system, as `DrawAnchor`;
  display only: not saved, not hashed, read by no system, so set it again after a load.
- **Task handlers** (`Meitou.Simulation.Ai`, [task starts](simulation.md#task-starts)): a registered system implementing `ITaskOwner` gets
  `RegisterTasks(TaskHandlers)` once when the world is made, in system order, and registers an `ITaskHandler` (`Start`, `End`, `Done`) per
  `CharacterTask`, per row (`Register(TaskType, handler)`, a mod's row from 1000 up) or per row on a site (`RegisterOnSite`). One handler per
  key: a later registration replaces an earlier one, so a mod system replaces a standard handler only when it sits after that handler's system.
  `Register(row, handler)` with a `TaskType` row of the mod's own (1000 up) sends every start of that row, whatever its `CharacterTask`, to the
  mod's `ITaskHandler`: `Start` (the row is eligible, the fight and the task before have ended, the provenance `CharacterCold.Running` is
  recorded), `End(task, TaskEnd)` when a serial start replaces it (a fight's too) or `TaskStart.End` ends it (`Replaced`, `Stopped`, `Done`), and
  `Done` (by default: the character's task is no longer that task; the player's order queue reads it). No handler runs for `TaskStart.Stand` (a
  knock-out or a death, a trade or a conversation stopping an AI walk or stand), for the AI's own starts in its parallel think
  (`TaskStart.StartOwn`) or for the act-out's own `Step` / `StepTo`, so a mod also checks its characters in its own serial step (alive, not down,
  `Running` still its row and running the task). Start each walk with `TaskStart.Walk`: a `StepTo` keeps the provenance of the task it steps
  from. A row's handler takes the place of the task's, so the engine's walk does not start by itself: call the task's own (`tasks.Of(task)`) from
  it to keep it. `Register(CharacterTask, handler)` replaces the engine's handler of that task for every row; a mod registers rows only. A mod
  that takes a task or a row below 1000 from the game or another mod all the same is named in the log with what it took. A row
  from 1000 up has one owning mod: claim every number you use as a row (`AddJobType` or `AddGoalType`; one number may be both of one mod's); a
  mod's `Register(row)` or `RegisterOnSite(row)` of a row another mod claimed, or registered first, throws. Handlers run in the serial phases
  only (`TaskStart.Start` throws in a parallel one). Handlers are registered only inside `RegisterTasks` (a `Register` elsewhere throws; a system
  added by `World.AddSystem` gets its `RegisterTasks` too). A throw from a mod system's `RegisterTasks` (a refused row included) is logged, that
  system's registrations are undone and the system is stopped (Tick systems above); the world is still made. The handlers a mod system
  registers in `RegisterTasks` are guarded (`ModTaskHandler`): a throw from
  one, whichever system started or ended the task, the engine's included, is a fault of the registering system (it stops, Tick systems above),
  and the task starts or ends without the handler from then on (**Observed**, by reading `TaskHandlers.RegisterMod`).
- **Goal claims** (`IGoalSource`, [claims](game/ai-tasks.md#perma-jobs) "Claims"): a registered system implementing it adds the (worker, target)
  pairs it acts out now in `Publish(World, SquadGoals)` with `goals.Add(squad, worker, GoalTarget.Of(body) or GoalTarget.At(site id))`. It is
  asked serially, in system order, each time a finder takes a snapshot (`SquadGoals.Of`) and once at the end of every tick; a pair stays claimed
  3 s after it was last published (`World.Claims`, `GoalClaims.Seconds`). The finders that skip what a squad mate already works on
  (`SquadGoals.Working`, `IsMine`: NPC looting, the medic and splint finders, captive exports, production errands) then skip the mod's targets
  too. It chooses nothing and starts nothing. `Publish` only reads the world, in a fixed order: the claims steer later starts, so they must be
  the same on every run. A mod's `Publish` that throws is logged and asked no more in that world (what it published before the throw stands).
- **Mod jobs:** `AddJobType(type, name)` (or `AddJobType(type, name, label)` with an optional `Func<PermaJob, string?>` run on the host's thread
  while a tick may be in flight, for the part of the jobs panel row after `name`, shown as `"{name}: {label}"`, translated through the mod's
  catalogues and kept on one line, falling through to the engine's target lookup and plain `name` when null or blank, logged once and disabled for
  the session on a throw) claims a task type number from 1000 up (`SimulationExtensions.FirstModCode`; the game's tasks stay
  below it; one mod per number, also refused when another mod holds it as a goal type; a mod may hold one number as both). The mod
  puts such jobs in `CharacterCold.Jobs` and runs them itself (an `IJobSource` its system registers, Chooser goals and jobs below); like the
  game's jobs, they are worked only while the character's jobs switch is on. Taking a mod job off the list does not stop a task the mod already
  started from it, so the mod checks that the job is still listed. The jobs panel names them `name`, and so does the HUD's Goal line while
  the character runs one and nothing else names its goal (`AiSystem.ActivityText`): a task from its job list (`TaskSource.Job`) whose job
  (`RunningTask.Job`), else whose row, is the type, on whatever movement task, Idle included, which would read Aimless. A save keeps each in its
  place in the list under Meitou keys (`meitou mjob<k>`, [save](formats/save.md)), out of the original's `pjob` list, with its building id but not a character
  target; a load puts it back while the type is registered and drops it otherwise.
  `AddJobOffer(new ModJobOffer(type, buildings, caption, takers))` (engine API, not in the original; after the type's `AddJobType`, one offer per
  type) lets the player give such a job: the menu of a finished building of the player's faction (any faction's with
  `Owners = ModJobOwners.Any`; the mod decides what using another's costs) whose record is in `buildings` (the one with
  its Dismantle, [ui-input](game/ui-input.md#context-menu-verbs); a built bed's too, a cage's own rows not) ends with `caption`, translated as
  the game's rows, for a selection holding a character `takers` allows (`ModJobTakers.People`, `Animals` or both), an animals-only selection
  included. Choosing it, Shift or not, queues the game's `AddJob`, which tests the building again and gives each selected living player
  character `takers` allows the job there: one per type, so a job of the type it holds moves to the new building in its place in the list (the
  mod checks the job's building as it checks that the job is listed; the same building changes nothing); the jobs switch turns on and the
  character plans again. Refused: a type the mod has not claimed, a second offer for a type, no building, a blank one or one that is no
  BUILDING of the loaded data, a caption that is blank, over 32 characters, holds a control character or is the label of one of the game's
  verbs, takers that are none or other than people and animals, an `Owners` that is neither. **Observed** (2026-11-22, scratch world with a
  headless interface): an animals-only selection is shown the row and takes the job, a person selected with it does not for an animals offer, a second building moves
  the job in its place between two game jobs, and another record's, another faction's (for the default `Owners`) or an unfinished building
  gives nothing.
- <a id="where-an-item-may-be-kept"></a>**Where an item may be kept:** `KeepItemIn(record, holders)` keeps items of an item record out of every
  bag, container and building storage whose record id is not in `holders` (none: a character's own grid only). A character's main grid, worn
  slots and the ground always take it; several mods naming one item add up (any holder one names takes it). The rule sits where the engine
  decides what a bag (`InventoryCommands.FitsInBag(item, bag)`), a container (`ContainerAccess.Takes`) and a building's storage
  (`MachineData.TakesByHand`, `Accepts`) take, so every path follows it: a drag (refused with "Invalid container type."), a right click, a give,
  a pick-up, a loot, a buy, a hauler's, stasher's or shop's choice, and a mod container's grid and sections whatever its own rule says; a bag
  holding a kept item stays out of a holder that refuses the item (`InventoryCommands.KeptIn`). Claims are made when `Initialize` returns (a mod
  that throws claims nothing) and read on any thread (`Meitou.Data.Gameplay.ItemKeeping`); items already in a refusing holder, a save's included,
  stay until taken out. Engine API, not in the original.
- **Item use:** `AddItemUse(record, handler)`, by item record string id; several mods may handle one record (one mod registers a record once),
  asked in load order until one uses the click, a later one only while the item is still in the inventory. A right click on such an item in
  a player character's own inventory window (or its bag), with no other character's window open and no trade, runs `handler(ItemUse)` (world,
  user, item, that character's inventory) in the player system's serial step, before the click would equip or move it (`ItemUses`,
  `src/Meitou.Simulation/Player`), for an item a quick move could act on (movable or limb section, not locked on). The click's token holds the
  marks the window showed, and neither the handler nor the quick move acts on an item that no longer carries them: a stale click never reaches
  a differently tagged item in the same cell (two items alike in record, cell, quantity, quality and marks are not told apart). True: the click
  is used (the handler removes a used-up item, `Inventory.RemoveOne`); false: the click equips or moves as usual. A throw is logged and counts
  as used. `ItemInstance.ModTag` is a free string a mod sets on an item (the character a note names), one shared by every mod;
  `item.SetTag(context.Id, value)` and `item.TagOf(context.Id)` keep a mark of the mod's own beside it, so two mods marking one item do not
  replace each other's (an empty value removes it). `ItemInstance.Tags` is all of them as stored, read-only to mods (`Meitou.Content.ItemTags`
  reads it; the engine's own `#loot` entry is a tracked blueprint's copy id, [loot-recovery](game/loot-recovery.md)). A click token made
  without `Tags` checks the shared mark alone. The marks are copied with the item, keep items whose marks differ
  out of one stack, are hashed when set, and are saved as `meitou mod tag` (the shared one) and `meitou mod tag <mod id>` (each mod's)
  ([save](formats/save.md#zone-files); a retagged ground item rewrites its zone). Where a mod is handed an item's mark (a text source's `Tag`, a
  tooltip context's `ModTag`) it is the shared one, and `TagOf(modId)` beside it reads a mod's own. A tooltip hint is the item's own
  description. **Verified** by `ModHookTests` (synthetic world): the click and its guards (stale tag, locked on), fall-through, and the shared
  mark's stacking, hash and save key.
- **Persistence:** a mod system implementing `IModSaveData` (`Write`/`Read(Stream)`) is saved under its name in the mod's sidecar file
  ([save](formats/save.md#mod-data)), captured between ticks with the save and restored right after `SaveLoader.Load`, before the first
  tick. `Read` runs only when the save has data for the system. Vanilla save files stay byte-exact. `AddSaveWritten(folder => ...)` on
  `ModContext` is told the full path of each save folder once the game has written it (Save window, quicksave, autosave), on the host's thread
  while a tick may be in flight (it must not touch the world), so a mod writes a file of its own beside the save; a throw is logged and the
  listener is not called again. The folder a load or import read is `world.Start.SaveFolder` (World ready). Data kept per character is keyed by the
  characters' lasting ids (Character ids, below), not by `CharacterId`, which is new for every world.
  **Verified** by `ModSaveRetentionTests`: when an existing outer sidecar cannot be read, the host keeps an owned copy of its original bytes for
  that world and mod, and every later capture copies them unchanged, even into a fresh output dictionary, calling neither that mod's system
  writers nor its world-state writer. Other mods and worlds are unaffected; missing files and valid outer files keep their normal behavior.
  Retention uses weak world keys, so it does not keep discarded worlds alive. **Observed** on load: the player sees a notice that the mod's save
  data could not be read (`meitou-mods/<id>.dat`) and the original file is kept unchanged, and the read failure's cause is logged.
- **Character ids:** `world.LastingIds.GetOrGive(character)` gives a character a `LastingId` (a non-zero 64-bit value) the first time any mod asks
  and returns the same one after: it stays with the character for life, across saves and loads, squad moves, recruiting, being taken captive and
  renames, and while an NPC's platoon leaves the world and comes back, where `CharacterId` is new for every world. All mods share the one id, so
  each keys its own data by it. `world.LastingIds.Find(id)` is the character in the world now, dead or alive, else none (never given in this line of
  saves, its squad off screen, or gone for good); `world.LastingIds.KeptIds()` lists the ids of every character the game still keeps, dead or alive
  (in the world, in a squad stored off screen, a platoon's or an unloaded wild site's, in a loaded save's record still kept), so an id a mod
  holds that is not among them belongs to a character gone for good (killed and removed, its platoon despawned or wiped out) and its data may be
  dropped; it scans the world, so call it now and then (after a load, once a game day), not per character per tick. `CharacterCold.LastingId` and
  `CharacterSnapshot.LastingId` read the id without giving one (none until asked), the snapshot's for interface sources; `world.LastingIds.IdOf`
  reads that of a member of a save's NPC platoon, made since the load or not (`Platoon.Saved.Members`; none while it is in the world or once the
  saved record no longer holds it), a pure read safe in any phase of the tick, a parallel one included. `GetOrGive` runs on the thread that
  ticks the world, between ticks or
  in a serial phase; it throws in a parallel phase and during a save, from the capture until the next tick (which covers `IModSaveData.Write`),
  whether or not the character has an id, so saving never changes the world's ids or loses one. A mod therefore gives the id when it first stores
  data for a character and reads `CharacterCold.LastingId` in its `Write` (a throw there is logged and that mod's data is not written). Ids are
  deterministic: the high half is chosen once from the world seed and the game hours, the low half counts up, and both are kept with the save, so no
  two characters of one game's line of saves share one. Two saves branched from one may give the same id to different characters made after the
  branch, and nothing tells branches apart, so a mod that keeps data outside the save (one file across saves) cannot rely on ids there. Saved in
  `meitou-mods/character-ids.json` ([save](formats/save.md#character-ids)); after a load a player character has its id when `IModSaveData.Read` and
  `IWorldReady` run, an NPC when its platoon is made. A character the save does not write loses its id, which is never given again. An import starts
  with none. Until a mod asks (or a save with ids loads) nothing is held, hashed or written; then the ids enter the state hash. Engine API, not in
  the original.
- **Character tags:** `world.CharacterTags` (`CharacterTags`) keeps one free string per mod id on a character, so several mods mark one
  character without overwriting each other (a rival, a war leader, the mod that named a character). `Set(character, context.Id, tag)` sets it
  (null or empty removes it; an empty mod id throws; false for a character not in the world) and gives the character its lasting id (Character
  ids, above) when it has none, so it runs where `GetOrGive` may and throws where `GetOrGive` would. Tags are kept by lasting id, so a tag goes
  where the id goes (saves and loads, squad moves, renames, an NPC's platoon leaving the world and coming back), and a new character in a reused
  slot starts with none. `Get(character or LastingId, mod)` reads one (null: none) and `Of(character or LastingId)` every mod's, by mod id in
  ordinal order; reads run in any phase, and the `LastingId` forms also for a character out of the world. `Find(mod, tag)` is the character in
  the world with that mod's tag (the lowest lasting id when several have it; none when none in the world has), `FindIds(mod, tag)` the lasting ids
  of all, in or out of the world (`LastingIds.KeptIds` tells which are gone for good); both scan every tagged character, so call them at a load or
  an event, not per character per tick. Saved with the ids in `meitou-mods/character-ids.json` ([save](formats/save.md#character-ids)); the tags
  of living characters in the world enter the state hash once any tag is set or loaded. Engine API, not in the original.
- **Character save fields:** `world.SaveFields` (`CharacterSaveFields`, `Meitou.Simulation.Saving`) keeps a mod's per-character values in
  the vanilla save, under keys of its choosing (an original plugin's own, so a save taken to the original keeps them):
  `SetInt`/`SetFloat`/`SetBool`/`SetString(character, CharacterSaveRecord, key, value)` and `Remove`, read back with `Int`/`Float`/`Bool`/
  `String` (null: none). `CharacterSaveRecord.Orders` is the character's GAMESTATE_AI `ai` record (the original's `OrdersReceiver`),
  `CharacterSaveRecord.Stats` its STATS record (an original plugin's `kills`, `kos`, `limbs` floats; **Observed** written into a captured
  save and read from a loaded one, 2026-11-24 scratch check); more records may come. A value set or removed is written into the record
  with every save, after the game's own keys; a key not set reads what the
  loaded save held (while the character keeps its link to that save: read at World ready and set what you keep). The game's keys (orders: `jobs`,
  `pjob<i>`, `pjobT<i>…`, `tjob<i>`, `tjobP<i>`, `tjobT<i>…`; stats: the 44 floats every saved STATS record has, the
  [STATS record keys](formats/save.md#compatibility-exceptions); both: `meitou …`; `CharacterSaveFields.IsEngineKey`) throw, as does a set in a
  parallel phase or during a save; set values are hashed. Without a set value nothing is hashed or written. Engine API, not in the original.
- **Work sites:** `WorldSnapshot.WorkSites` lists, once each, every site a living player character's job names (`WorkSiteSnapshot`: `Id` as
  jobs and commands name it, BUILDING `Record`, `Name`, `Kind`, `Owner`, `Position`): `WorkSiteKind.Building` (also in `Buildings`),
  `ResourceNode` (a rock mined in place), `TownMachine`, `TrainingDummy` and `Seat`; more kinds may come. The same list instance is handed out
  while unchanged. Engine API, not in the original.
- **Interface:** `AddUi(IUiExtension)`: namespaced styles, controls, actions, overrides and slot contributions (`UiSlots`), registered
  with each new interface (`ConfigurePlayerInterface`, Vulkan and Metal). A picture from the mod's folder is an image node:
  `new UiNode(id, UiNodeKind.Image) { Image = Path.Combine(context.Folder, "face.png") }`; a CHARACTER record's portrait is
  `{ Portrait = "<string id>" }` on the same kind of node ([native UI](native-ui.md#layout-input-and-lifetime)).
  A text box is `new UiNode(id, UiNodeKind.TextBox) { Text = text, Action = action, MaxLength = 32 }`: a one-line MyGUI `EditBox`
  (skin `Kenshi_EditBox` unless the style names one; `MaxLength` 0 is MyGUI's 2048). A click gives it the keys through the screens' edit focus
  (caret, selection, undo, clipboard: [edit boxes](game/ui-input.md#edit-boxes-and-keyboard-focus)) until a click elsewhere, Enter, or the box
  disappears or is disabled; meanwhile the interface's keys go to it, as for a window's box. Each change of its text runs `Action` with
  the new text in `UiActionContext.Text` (empty for clicks on other nodes). `Text` is the box's text: whenever the node's differs the box
  takes it, so a mod stores the text its action gets and echoes it, or sets another (empty to clear). Engine API, not in the original.
  A node's own looks override its style without registering one: `TextScale` (above 0, at most `UiHost.MaxTextScale`, 8), `TextColour`,
  `Opacity` (0 to 1, multiplied into its fill, picture, skin and text and into its children's; a transparent node still takes the pointer) and,
  on an image, `ImageCrop` (`UiImageCrop.Pixels(x, y, w, h)` or `UiImageCrop.Uv(u0, v0, u1, v1)`, not for a portrait) and `ImageAngle` (clockwise
  rotation about the box's centre in radians, finite, 0 upright, not for a portrait). Inline `#RRGGBB` tags
  colour a node's text after them (`##` is a #), as in the game's texts. `Tooltip` is the one-row text the game's tooltip shows while the
  pointer rests on the node (a label or picture under the pointer too), translated as its text; empty: none. A non-finite or out-of-range
  look leaves the contribution out and is reported, as a non-finite placement is. `Animated` lays the overlay out every frame while the node
  shows (fades), instead of at least 20 times a second. A contribution to `UiSlots.Overlay` whose root sets `ShowWithHudHidden` is also drawn while the interface is hidden (F7, not the
  cinema's clean picture or recorded frames), laid out every frame with no bindings, without input or portraits. Pointer events:
  `Pointer` (`UiPointerEvents` flags `Release`, `Drag`, `Wheel`, `Hover`) makes the node's `Action` get them besides the left press, all through
  `UiActionContext`: `Kind` (`UiEventKind`: `Press`, `Text`, `Release`, `Drag`, `Wheel`, `Enter`, `Leave`, `Submit`), `Node` (the asking node's id),
  `Position`, `Start` (the press), `Delta` (since the last drag event), `Wheel` (steps, above 0 up) and `Over` (for a drag or release, the
  topmost overlay node's id under the pointer, a drop target). A left press on a node or a child is held by the nearest one asking for
  `Release` or `Drag` (while held the world does not see the pointer), which gets each move and the release wherever it happens. A node with no
  such holder gets its `Press` on the click, as the game's buttons: the left release over the node pressed (`Start` the press, `Position` the
  release; released elsewhere, nothing). The wheel and hover go to the nearest asking. `Buttons` gives the nearest asking node the presses of the other buttons (right, middle, extra) as `Press`
  with `UiActionContext.Button` (the left for every other press); such a press is then the node's, not the game's (no context menu, no
  order). A window is made draggable by adding `Delta` to its placement. `UiNodeKind.ScrollView` lays out its
  children by its flow shifted by its offset and clipped to it; while they overflow it shows a `Kenshi_ScrollBarV`-skinned bar (14 pixels, at
  its right, unless `ScrollBar` is false); the wheel over it or a child that does not take the wheel, the arrows (`ScrollStep`, 24 pixels),
  the track (a page) and the thumb scroll it. Its offset is kept by the extension and node id across frames and clamped to its content, and
  is forgotten when the extension is disposed. `registration.ScrollOffset(nodeId)` reads it (pixels from the top of the content, as last laid
  out or set; 0 for one never scrolled) and `registration.ScrollTo(nodeId, offset)` sets it (finite; below 0 is 0; the next layout clamps it to
  the content), on the host's thread, for the extension's own scroll views (a screen control's too, which takes no wheel or bar input). A text
  box whose node sets `Focus` takes the keys when it shows with it and did not the frame before (so a node kept set focuses once; not a
  disabled box), the caret at the end; Enter in a mod's text box lets go of the keys and runs its `Action` as `Submit` with its text. Events run
  on the host's thread like any action; a throw is reported each time and leaves the press held until the release. With no overlay node
  nothing changes. Engine API, not in the original. **Observed** (scratch program, headless UiHost and MyGuiScreenHost): `Buttons`,
  `ScrollTo`/`ScrollOffset` with clamping, `Focus` once per request and `Submit`; no test, not seen in a running game.
  `Tint` (RGBA, each 0 to 1) is multiplied into a node's picture (image, portrait) and skin, as MyGUI's `Widget::setColour`; its text keeps
  `TextColour`. `PortraitOf = characterId` on an image node draws that character's live portrait as the squad bar does (current gear and
  pose): the cell the host already draws it in (squad bar, squads screen, character trade row), else a free one after those and before the
  conversation's; a character not in the snapshot or past the free cells shows nothing. The overlay, screen controls and screen overrides
  (`UiWidgetOverride.PortraitOf`) share the cells each frame: one cell per character however many ask, and a cell no one asks for is free the
  next frame. A root of `UiSlots.Overlay` picks its layer with
  `Layer` (`UiOverlayLayer`): `Hud` (default: over the HUD, under the windows), `Back` (under the HUD and windows, over the name tags,
  floaters and speech; the original's `Back` layer) or `Popup` (over the windows, under the right-click menu and tooltips); input follows the
  drawing order. The native Meitou HUD draws every layer over its docks and under its windows (a `Popup` stays over a mod's own screen), so there an open window takes the press and Esc
  closes it before a mod sees the key; in the Faithful style Esc reaches mods first only while a `Popup` overlay is arranged. `UiFrameContext.Measure(text, font, scale)` (also `UiScreenContext.Frame`) answers a caption's size in pixels as the painter
  draws it at that `TextScale` (widest line, lines' height), zero on a host without a painter. Engine API, not in the original. **Observed**
  only by building; not seen in a running game.
- **Fallback fonts:** `registration.AddFallbackFont(path)` (`UiRegistration`, in `IUiExtension.Register`) adds a TrueType or OpenType font
  file that every interface text draws a character from when its own font lacks it (Chinese, Japanese or other scripts, symbols, letters with
  marks the game's fonts do not have), after the files added before, ahead of the font's substitute glyph; the font's own glyph still comes
  first, also outside its `Codes` in Faithful mode. A relative path is in the mod's folder; a full path may name a file elsewhere, such as one
  of the Kenshi folder's language fonts (`locale/zh_CN/gui/fonts/TTDaHeiJ.ttf` under it). The glyph is drawn at the text's size and hinting
  (its own hinting failures do not change the font's); the line height and baseline stay the font's own, and no kerning applies between
  fallback glyphs. False when the file does not exist or was added already; a file FreeType cannot open, or one with no outlines, is skipped
  for every font and logged once. Text drawn before is drawn again with it. Kept for the process. Cost: once per character and font size the first time it is drawn, nothing for characters
  the game's font has. In Meitou mode the Kenshi folder's language fonts follow the added ones ([mygui](formats/mygui.md)); in Faithful mode
  only the added ones are asked, and with none nothing changes. Engine API, not in the original.
- **Interface actions:** `context.Interface` (`ModInterface`) acts on the game's screens from the host's thread (a UI action, key action, menu
  row, hit feed): `OpenScreen(ModScreen kind, ScreenTarget target)` opens `CharacterEditor` (a recruit's edit, free with race and gender kept,
  of `target.Characters`; false while no listed character is in the snapshot yet, so a mod opening it on a character made this tick tries again
  on later frames, or while an editor or a modal screen is open), `Overview` (tab `target.Tab`: 0 map, 1 faction, 2 research, 3 crafting, 4
  squads), `Build` (build mode, as B) or `Tutorials` (the F1 window on row `target.Tab` at its first page; false for a row it does not list or
  over a modal screen); `IsOpen(kind)` and `ScreenBounds(kind)` (the window's last placed rectangle in pixels, null while
  closed) read them; `BuildEntries()` lists the build window's buildings in its own order (`UiBuildEntry`: BUILDING id, name, category, group,
  group index; none while it is closed; only what its search row keeps), `BuildChoice` is the building it holds chosen and `ChooseBuild(id)` chooses
  one as clicks on its category, group and variant, emptying the search when it hides that building (false when the window is closed or does not
  list it). A call off the host's thread or without an interface
  answers false, empty or null and is logged once per mod and problem. Display state only: nothing enters the state hash or a save. New
  `ModScreen` kinds are added at the end. Engine API, not in the original.
- <a id="tutorials"></a>**Tutorials:** `AddTutorial(title, params pages)` during `Initialize` adds a row to the Tutorials window (F1) after
  the game's 34 tutorials and the earlier mods' rows, in load order, and returns its `ModTutorial` (`Mod`, `Title`, `Pages`, and `Row`, its row
  once the mod's registrations are taken, -1 before). The title and pages are English, shown through the mod's `Tr` each time the window is drawn,
  and paged with the window's own buttons. A mod's row is read-only: ACTIVATE stays off, so it never enters the tutorial panel, has no trigger
  or highlight and is not written to `__tutorials.data`. `Interface.OpenScreen(ModScreen.Tutorials, new ScreenTarget(Tab: tutorial.Row))` opens
  the window on it. A blank title, no pages or a blank page throws; refused in a server-only plugin. Engine API, not in the original.
- **Game speed:** `context.Interface` also sets the game clock through the speed buttons' and pause key's own path, on the host's thread as
  above. `Speed` (0 while paused by the player), `Paused` (no ticks run: the player, a menu or the loading pause) and `Speeds` (1 and the
  player's two fast speeds) read it; `SetSpeed(speed)` is a speed button (0 the pause button; above `MaxSpeed`, 20, refused); `Pause(true)` is
  the pause key's pause (the speed it resumes at is stored) and `Pause(false)` its resume (only while the speed is 0). `HoldPause()` returns a
  `ModPauseHold` for a mod's window: the first hold of all mods keeps the player's speeds, each hold pauses the game when it runs, and
  releasing the last (`Release()` or `Dispose()`) puts the kept speeds back while the game is still paused, so a speed the player chose
  meanwhile stays. A load or a new game ends the holds the same way, before its own pause (`Held` false). Refused calls answer false, 0,
  none or null. The clock decides only how many fixed ticks a frame runs, so speed never changes a tick's result or the state hash. Engine
  API, not in the original. **Observed** with a scratch program against a stub interface (speeds, pause and resume, nested holds, a player's
  speed kept, another world, off-thread refusal) and in a running game (holds over loads, *Pause after loading* on and off); no test yet.
- **Hiding the interface:** `context.Interface.HoldHidden()` hides the game's interface as F7 does while a view of the mod's own takes the
  screen (a map, a cinematic), and returns a `ModHiddenHold`; an overlay root with `ShowWithHudHidden` is still drawn. Several mods may hold it:
  it is back once the last hold is released (`Release()` or `Dispose()`) and the player has not hidden it too. The player always wins: F7,
  `hud show` and Esc (which then goes on to `AddKeyInput` and the game menu) bring it back and drop every mod's hold. A load or a new game drops
  them too, and a fault in a mod's frame or key action (`AddKeyAction`) callback that mod's own. `Held` is then false; don't hold again for the same view. Photo mode
  leaves the holds alone. Hold it where the view's nodes are made, but release it from the mod's frame (`AddFrame`) as well: no nodes are made
  under `--no-gpu` while the interface is hidden, in the cinema's clean picture or in recorded frames. Host thread; null when refused. Display
  state only: nothing enters the state hash or a save. Engine API, not in the original. **Observed** with a scratch program on the game's own
  session and interface, both styles (two mods' holds, F7, `hud show`, Esc, photo mode's switch, another world, both faults, an off-thread call).
- **Screen controls:** in `Register`, `registration.AddScreenControls(screen, anchorWidget, placement, context => node)` adds a `UiNode` tree
  to a faithful screen (its id as the interface registers it, e.g. `stats`, `inventory`, `dialogue`, `bench`, or its kind: a pinned inventory
  is `inventory`) or the HUD (`UiScreens.Hud`; the time controls are `TimeMoneyPanel`), laid out against the arranged widget named
  `anchorWidget` by `UiAnchorPlacement`: `Inside` its rectangle (clipped to it), or in a rectangle of its size just `Above`, `Below`, `Left` or
  `Right` of it (clipped to the screen only, so it may lie outside the window). The node's `Placement`, flow and styles work as in the overlay
  (a skin's parts and the smallest size a text is drawn at follow the Interface scale setting, on the classic HUD up to 100 %; the text itself has
  the node's own `TextScale`); it
  is drawn over the screen after its own controls, and a node's `Action` names an action of `RegisterAction`, run on a click (the screen's
  click sound first) with the pointer as `Position` and `Start` (screen pixels; earlier builds left a click's `Position` zero). A node (or a
  parent) asking `Pointer` `Release` or `Drag` holds a left press as on the overlay: its press runs at the
  button's down without the click sound, then each move (`Delta`) and the release reach the holder wherever the pointer goes (`Over` names
  overlay nodes only), and the screen sees none of it (no window drag); `Buttons` works as on the overlay. The wheel, hover and a scroll view's
  bar are the overlay's only. `UiScreens.ItemCells` as the anchor builds once per item cell of a character window (inventory, bag, limbs, loot), at
  most 128 cells per source and frame, with `Item` set; `UiScreens.Portraits` on the HUD builds once per squad bar portrait shown (anchor: its
  picture, clipped to the bar's page), with `Character` the member. On the overview anchored to `MapImage`, `Anchor` is the whole map image
  (it pans and zooms) and `Map` (`UiWorldMapView`, see "World map input") is set while the Map tab shows. `UiScreenContext` gives `Screen`, `Kind`, `AnchorWidget`, `Anchor` (the arranged
  rectangle), `Character` (a character window's own, the stats window's selected, the NPC talked to, the character editor's current character (null for one not in the world yet), the HUD's selected or lead; null for
  none), `Building` (a machine or storage window's site id), `Item` (`UiScreenItem`: the holder, an `ItemOwner`, and the `InventoryItemView`),
  `Snapshot`, `Tick`, `Enqueue` (from an action), `Frame` (registered controls), `Widget` (`UiScreenWidget`: the anchor's name, type, caption,
  action, argument, rectangle and enabled state as arranged) and `State` (see "Screen overrides"). Return null to add nothing. Nothing shows while the
  screen is closed or its layout lacks the widget (a UI mod's), and without a source the screens are as before. A text box node works as on
  the overlay (see "Interface"). The
  source runs on the host thread each time the screen is arranged (each frame it is open), so it must be cheap and must not touch the world.
  At most 256 controls of all sources per screen (the rest left out, logged once per screen); a source that throws or lays
  out a node not finite is logged once and dropped; an action that throws is logged. Engine API, not in the original. **Observed** with the
  installed HUD and stats layouts headless (placement, clicks, disposal); no test yet, not seen in a running game.
  `UiScreens.SquadCells` on the overview builds once per squad box its Squads tab shows (anchor: the box's root widget, at most 128), with
  `UiScreenContext.Squad` the squad's id (as `SquadView.Id`). Not seen in a running game.
- **Screen overrides:** in `Register`, `registration.AddScreenOverrides(screen, widgetPattern, context => override)` changes a faithful screen's
  or the HUD's own widgets (screen as for screen controls). Each time the screen is arranged, after its own content and before the extensions'
  screen controls, the source is asked for each arranged widget whose name matches `widgetPattern` (exact, or `*` and `?` wildcards; at most
  512 widgets per source and frame), with `UiScreenContext` (`Widget` the widget, `AnchorWidget`/`Anchor` its name and rectangle, `Item` for an
  item cell, `Character` for a portrait or the screen's) and answers a `UiWidgetOverride` (null: no change): `Caption` (its text, at most 4096
  characters, inline `#RRGGBB` tags as in the game's texts), `TextColour` (RGBA, each 0 to 1, before the skin's), `PortraitOf` (a
  `CharacterId`: the widget's own picture is replaced by that character's live portrait, cells shared as for an image node's `PortraitOf`
  under "Interface", so a layout's image box shows a recruit's own face) or `Visible` false (left out:
  not drawn, not clicked; its children are widgets of their own). Sources apply in registration order, each seeing the last one's changes.
  `UiScreenContext.State` is what a screen keeps to itself, by key: the stats window's `selected` (the stat its description shows: a stat's
  number as in its rows' `stat:N` actions, a mod skill's `mod:N`, empty for none) and `race-bonus-line` (the race XP bonus paragraph its
  description body `stat-description-body` ends with after a blank line, empty when it shows none); other screens publish none yet. It runs on
  the host thread and must be cheap and not touch the world; a source that throws or answers a caption too long or a colour out of range
  changes nothing that frame and is logged once and dropped. Without a source the screens are as before. Engine API, not in the original.
  **Observed** (scratch program, headless UiHost with stats-like controls, and screen-control drags and buttons); no test, not seen in a
  running game.
  `Bounds` (a `UiRect` on screen, finite, size not below 0) places the widget: its skin's template parts (`TemplateOwner`) move with its corner,
  its child widgets do not (match them too), its clip stays its parent's; clicks follow it. Not seen in a running game.
- **Map markers:** `UiRegistration.AddMapMarkers(markers)` puts markers on the world map (Overview's Map tab). `markers` gets `UiMapContext`
  (the snapshot the map is drawn from and its zoom level, 0 for the whole map to 2) on the host's thread each frame the map shows, so it
  must not touch the world, and returns `UiMapMarker`s: a world point (X, Z), an image group of the game's map marker set
  (`Kenshi_MapMarkers`: Town, Village, Outpost, Ruin, Camp, Nest, Workcamp, SmallPlace, Character, Movement, NewDiscovered; names are
  exact), a tint, an optional label (shown from zoom level 1) and tooltip (rows split by new lines, a tab between a row's label and value,
  as a place's), the least zoom level it shows at and a size against the group's image. They are drawn after the towns, camps and outposts
  and before the tracked squads and the player's characters, centred on their point and sized as a place's are. A mod keeps its markers
  itself (in its `IModSaveData` to keep them across a load). A marker may draw a picture of its own instead: `Image` (an init property, set
  as `new UiMapMarker(...) { Image = "icons/camp.png" }`) names an image file by a path relative to the mod's folder (`context.Folder`); a
  rooted path or one leading out of the folder is refused. The file must be a PNG or DDS file of at most 8 MB and 1024 pixels a side. It is drawn
  tinted as a group's is and stretched to `Group`'s image size when `Group` names one of the set, else to 32 by 32 pixels (`Group` empty), times
  the size; it shows once read (a frame or two after it first appears), and its texture is freed once no marker names it. A mod may name at
  most 64 different files in a session. A marker whose image is refused, missing or cannot be decoded is left out alone, with one log line per
  file and reason; the mod's other markers stay, and a refused file is looked at again a second later (a file the mod writes while the game
  runs). Several mods may each use their own files at once. A source that throws or gives a marker with a group the marker set lacks (with an
  image: a group neither empty nor in the set), a point, tint or size not finite, a size not above 0 or a zoom level outside 0 to 2 is logged
  once and dropped.
- **Map lines:** `UiRegistration.AddMapLines(lines)` draws lines on the world map in both interface styles, over the map image and its roads
  and under every marker (a route, a border, a patrol's beat). `lines` is asked as a marker source is, with the same `UiMapContext`, and returns
  `UiMapLine`s: the world points (X, Z) the line goes through, its colour (RGBA, 0 to 1), its width in pixels at UI scale 1 and the least zoom
  level it shows at. Pieces too short to see at the map's zoom are left out, so one array of points serves every zoom and may be kept between
  frames; corners are not rounded, and fewer than two points draw nothing. A source that throws or gives a line without a points array, a
  point, colour or width not finite, a width not above 0 or a zoom level outside 0 to 2 is logged once and dropped. Engine API, not in the
  original. **Observed** (2026-12-26, macOS Metal, both styles): the whole map and zoomed in, with and without roads.
- **Overhead name tags:** `registration.AddNameTagOverrides(context => override)` controls and customises overhead character name tags in both
  UI styles (`StealthView.AddNameTags` and `StealthView.TagClearance`, so speech bubbles adjust clearance to match). The source runs on the host
  thread each frame for each living, on-screen character within tag range (skipping characters hidden by stealth or undrawn non-viewer
  characters), so it must be cheap and must not touch the world. `UiNameTagContext` gives `Character` (`CharacterSnapshot`), `DefaultVisible`
  (whether the game shows the tag by default), `Own`, `ShowNames`, and the effective `Visible`, `Caption`, `TextColour`, `Subtitle` and
  `SubtitleColour` after earlier sources. `Caption` starts as the name the tag would show, what the mods' text sources (`AddText`) made of it
  included, so a source that adds to it keeps theirs. `UiNameTagOverride` answers `Visible` (true
  forces the tag on even for non-player characters such as player-owned slaves, quest targets or bounties; false hides it), `Caption`
  (display-only replacement, at most 200 characters), `TextColour`
  (RGB 0 to 1), `Subtitle` (extra line under the tag, at most 200 characters) and `SubtitleColour` (RGB 0 to 1); any null field keeps the
  previous value. Sources apply in registration order with zero per-character heap allocation; a source that throws or returns a blank/overlong
  text or non-finite colour is logged once and dropped. Without a source nothing is asked.
- **Interior opener filter:** `registration.AddInteriorOpenerFilter(context => opens)` decides which characters open the building they stand
  in (roof off, upper floors hidden). Without a filter the viewer's own characters do, all of them, also a squad nobody can select
  (`Squad.Independent`), and nobody else. The filter runs on the host thread each frame for each character inside a loaded building, so it
  must be cheap and must not touch the world. `UiInteriorOpenerContext` gives `Character` (`CharacterSnapshot`), `Building` (its placement
  id, as in `ModFrame.ShownFloors`), `Own` (one of the viewer's own characters), `Followed` (the camera follows it) and `Opens` (whether it
  opens the building by default or after earlier filters). True lets the character open the building, whoever it is; false keeps it from
  opening it; null keeps `Opens`. So a town's own guards and shopkeepers can walk in and out under closed roofs, and a followed stranger or
  an ally can open the house it enters. One of the viewer's own characters that does not open its building is treated in there as anyone
  else: with the `closedinteriors` switch on it is not drawn, posed, clicked or box selected while the building is closed over it, and its
  task bar does not show; its name tag stays (`AddNameTagOverrides` hides it) and its portrait still selects it. It shows again as soon as
  another character or build mode opens the building. A building whose last opener left, or is refused from now on, stays open for the usual
  10 s of game time. What build mode opens for furniture is not asked about. A carried character counts where its carrier stands, and
  `ModFrame.ShownFloors` holds the last frame's view while the filter runs. What needs the building in the view waits while it is closed:
  `ModFrame.HideSurfaceOutside` and the camera's way down into a basement. The simulation takes a building with one of the viewer's own
  characters in it as shown whatever the filter answers, so the lines said there and the reactions they carry (a guard's to an intruder) stay
  the same; a building opened for someone else counts as shown too. Filters run in registration order, the last answer wins; one that throws
  is logged once and dropped, and it goes with its mod's registration. Without a filter nothing is asked;
  with one, a frame costs about 0.1 ms more at 60 to 100 characters on a low-end laptop. Engine API, not in the original.
- **Map marker filter:** `UiRegistration.AddMapMarkerFilter(filter)` filters the game's own world map markers: `filter` gets a
  `UiMapMarkerAsk` for each place (towns, villages, camps, nests, ruins, the player's outposts; their New Discovered mark and label go with
  them), tracked squad, player character, another clan's character on a server host's or admin's map and the camera each frame the map is
  shown, on the host's thread, so it must not touch the world, and returns the tint to draw the marker in or null to hide it. The ask gives the `UiMapMarkerKind`, the
  marker's control name (`map-town-<n>`, `map-camp-<site>`, `map-outpost-<n>`, `map-squad-<key>`, `map-character-<id>`, `map-clan-<faction>-<n>`, `map-camera`), the world point (X, Z),
  its image group, the tint so far, and for a character its id and whether it is selected. Filters run in registration order, each asked
  with the tint the one before left; a hidden marker asks no later filter. So a mod hides the characters it runs in the background (a
  town's settlers in hidden squads), recolours squads by its own rule, or hides places for a fog of war. The mods' own markers
  (`AddMapMarkers`) are not asked. A filter that throws or gives a tint not finite is logged once and dropped; it goes with its mod's
  registration. Without a filter nothing is asked.
- **Right-click menu rows:** in `Register`, `registration.AddCharacterMenuVerbs(context => rows)` adds rows to a character's right-click menu
  after the game's own. The source runs on the host thread whenever the game asks for the menu, which includes every frame a character is under
  the cursor (whether it offers a menu decides what a right click there does), so it must be cheap; a tick may be in flight, so it must not
  touch the world. It gets `UiMenuContext`: the target's snapshot, the selection and the cursor as the menu is built, `Shift` and `Tick` read
  when asked (so a chosen row sees them as the player chooses it), and `Enqueue`; a chosen `UiMenuVerb` queues commands. Return no rows to keep
  a plain right click (a row makes the character offer a menu). Shift does not turn a mod row into a job; the row reads `Shift` itself. A row
  with `Unavailable = true` (the selection cannot carry it out now, e.g. it lacks the item) is greyed while the Interface setting "Unavailable
  menu rows" is Greyed (the default): a plain click does nothing, a Shift click chooses it, so the mod can set up a job for later; on Faithful
  it is drawn and chosen as any row ([unavailable rows](game/ui-input.md#context-menu-verbs)). Menus
  that stay empty or fixed get no mod rows: no selection, a body the first selected carries (Put Down only), a body someone outside the player's
  faction carries; an animals-only selection keeps only the original's animal verbs. A source that throws, or returns a row without a caption
  or action, is logged once and dropped for the session; a row's action that throws is logged.
  `registration.AddMenuVerbs(context => rows)` is the same for every target: `UiMenuTargetContext.Target` (`UiMenuTarget`: `Kind`, the
  menu's `Name`, `Position`, and by kind `Character`, `GroundItem`, or the container's, door's or building's `Id` and `Record`) with the
  selection, cursor, `Shift`, `Tick` and `Enqueue`; it is asked only with a selection. Both register into one list: a character's rows from
  either come in registration order, under the same rules (`Unavailable` included, for every kind). Kinds: `Character`, `Container`, `Door`
  and `Building` (a player-built site, also a bed's or cage's, or a town or camp machine, after the game's rows; the machine's `Id` is
  `townwork:` plus its placement key or furniture id, `Record` its BUILDING; benches picked as containers stay `Container`), `Furniture` (a cage that
  is no player-built site, a town's or camp's: `Id` its fixture id, `Record` its BUILDING, after the cage's rows; a caged character's press opens
  that menu and its `Character` one beside it), `GroundItem` (the hold
  menu: Pick Up, a bag's Pick Up / Steal and Loot, then the rows; a quick click still picks up) and `WorldPoint` (the ground under the cursor, `Position` the point; an untitled
  menu of the rows; a quick click still moves there). A target that gets no rows behaves as without the mod. Engine API, not in the original.
  **Observed** headless (rows, faults; not the menus in a running game).
  A `UiMenuVerb` takes `Colour` (RGB 0 to 1, clamped; an unavailable row stays greyed). `registration.AddMenuRowOverrides(row => override)`
  changes any menu's rows, the game's and the mods', as the menu is built (also each frame a target is under the cursor: cheap, no world):
  `UiMenuRowContext` gives the title, the row's own label untranslated (`Pick Up`, `Steal`) and chance column, its index, the `Target` the
  mods' rows were asked for (null for menus without one: turret, town machine; for a cage, its building) and the selection;
  `UiMenuRowOverride` answers `Caption` (translated as the game's, chance kept; at most 200), `TextColour` or `Visible` false. Sources apply in
  registration order, each seeing the last caption; a throw or a bad answer drops the source (logged once). Not seen in a running game.
- **World map input:** `registration.AddMapInput(input => taken)` gets `UiMapInput`s while the overview's Map tab shows, in either UI style: `Press`
  (a mouse button down over the map image or its markers, not over a mod's own control, which its screen takes), `Key` (a key no text box took;
  `Typing` says whether one has the keys; Esc among them, before it closes the map, while no other window holds the keys) and
  `Closed` (the map stopped showing; every handler hears it). Each carries `Button` or `Key`, `Point`,
  `Shift`, `Ctrl`, `Alt`, the `View` (`UiWorldMapView`: the map image and viewport on screen, the zoom level and UI scale;
  `ScreenToMap`/`MapToScreen` for map points 0..1, `ScreenToWorld`/`WorldToScreen` and the static `MapToWorld`/`WorldToMap` for world X, Z),
  `Snapshot`, `Tick` and `Enqueue`. Returning true takes the press or key from the game (no pan, no move order, no hotkey); the first handler in
  registration order that takes it ends the round. It runs on the host thread and must not touch the world. A handler that throws is logged once and
  dropped. Draw on the map with `AddMapLines` and `AddMapMarkers`, or put controls over it with `AddScreenControls("overview", "MapImage", ...)`
  (Faithful UI style only: the Meitou style's Map tab does not draw screen controls). Engine API, not in the original.
- **Interface keys:** `registration.AddKeyInput(input => taken)` gets each key going down to the game's interface (`UiKeyInput`: `Kind`
  `Down`, `Key`, `Ctrl`, `Shift`, `Alt`, `Modifiers`, `Cancel` (Esc), `OpenScreens`, `Snapshot`, `Tick`, `Enqueue`) before the interface uses
  it: before Esc cancels a drag, closes the top window or opens the game menu, before window hotkeys, map input and the game's bindings
  (key actions included). Returning true takes the key from all of them; the first handler in registration order that takes it ends the
  round. So a mod cancels its pending action on Esc, gives Tab a meaning while its window is open, or captures a key for `Rebind`, only while
  it wants to. Not while a text box has the keys, over the title or while the interface is hidden; keys the host takes before the interface
  (a mod's chord, photo mode's P, F7, the settings and console keys, the F10 menu) never arrive. Host thread; it must not touch the world. A
  handler that throws is logged once and dropped. Without a handler keys go as before. Engine API, not in the original.
- **Debug rows:** `AddDebugCommand(label, run, hasField)` adds a row to the F10 menu after the vanilla ones. `run` gets
  `DebugCommandContext` (field, selection, camera target, tick, `Enqueue`) on the host thread while a tick may be in flight, so it must
  not touch the world; it returns the status line, and a throw shows as the status.
- <a id="console-commands"></a>**Console commands:** `AddConsoleCommand(name, usage, help, run)` adds a dev console command (name: letters,
  digits, dashes; another mod's name refuses the mod, a game command's is left out with a log line), listed by `help` with the mod id after its
  help. `run` gets `ConsoleCommandContext` (the words after the name, the selection, the camera target, the last snapshot, the tick,
  `Enqueue`) on the host thread while a tick may be in flight, so it must not touch the world; its return is printed, a throw shows as an
  error line. Engine API, not in the original.
- <a id="networked-commands"></a>**Networked commands:** `RegisterCommand<T>(name, codec, allow)` (API 9) names a `SimCommand` type of the mod
  for a command that crosses from one machine to another. `codec` (`Meitou.Simulation.Network.ICommandCodec<T>`) writes the command's fields
  and reads them back for a given tick; `allow(world, command)` (optional) decides whether a world takes one received from another machine.
  The type is known everywhere as `<mod id>:<name>` (name: 1 to 64 letters, digits, dots, dashes, underscores); a key or type registered twice
  refuses the mod. `SimulationExtensions.Commands` (`ModCommands`) holds them: `Encode` gives the key, the tick (little-endian `Int64`) and
  the payload (`BinaryWriter`, UTF-8 strings), `TryDecode(bytes, seat)` reads them back stamped with the seat of the connection they came over
  (`SimCommand.Seat`, never taken from the payload; false for an unknown key or unreadable bytes, a codec's throw logged under its mod), `Allows`
  refuses a seat not at the world and runs the check between ticks or in the inputs phase (a throw refuses). Queuing locally is `Enqueue` as for
  any command; on a joined player's game `Enqueue` sends it to the server, whose hub reads it through the server's own registrations (both ends
  need the mod). Engine API, not in the original. **Observed** with a `--server --listen` game and a joined headless client, both running a code
  mod that registers commands: a command enqueued on the client was applied by the mod's system on the server.
- <a id="networked-snapshot-extras"></a>**Networked snapshot extras:** `RegisterSnapshotExtra<T>(name, codec)` (API 9) names a type a mod's
  `ISnapshotSource` publishes into `WorldSnapshot.Extras` for one that crosses from a server to a replica. `codec`
  (`Meitou.Simulation.Network.ISnapshotExtraCodec<T>`, `T` a class) writes the extra and reads it back (`BinaryWriter`/`BinaryReader`, UTF-8
  strings); the type is known everywhere as `<mod id>:<name>` (name as for commands), a key or type registered twice refuses the mod.
  `SimulationExtensions.SnapshotExtras` (`ModSnapshotExtras`) holds them: `Encode(extras)` gives a `ModExtraBlob` (key, payload) for each extra
  whose type has a codec (an extra without one stays on the machine that published it; a codec's throw leaves its extra out, logged under its mod),
  `Decode(blobs)` makes the extras again on the replica: every frame it receives once its code mods have started fills `WorldSnapshot.Extras`
  from `WorldSnapshot.ModExtras` through its own mods' codecs (`ReplicaModExtras`, on its network thread, decoding again only when the bytes
  changed; a type the replica's mods did not register is left out). A server's world encodes them at every publish (`WorldSnapshot.ModExtras`);
  a single player's world makes none. The extra is the same for every seat (the source publishes from the world, not for a seat). No manifest
  change, so no new API version. Engine API, not in the original. **Observed** with the same server and client: every frame the client's session took carried the mod's decoded extra.
- <a id="carriers"></a>**Carriers** (`Meitou.Simulation.Carriers`; engine API, not in the original): moving things a mod simulates that carry
  characters, bodies and buildings (a vehicle, a ship, a lift). A carrier's id is a `CarrierId`: the owning mod and the mod's own number,
  made by `context.Carrier(number)` or `CarrierId.Of(modId, number)`, so two mods' carriers never share one. Every hook is inert while no mod
  uses it.
  - `CharacterCold.ModHold = new CharacterHold(carrier) { Lean }`: the mod holds the character in place, beside the game's own holds (a
    shoulder, a bed, a cage). Its own movement, separation and facing stop, and the snapshot draws it where the mod puts it each tick, leaned
    by `Lean` (`CharacterSnapshot.HeldBy` names the carrier). When a system of the mod is stopped after an error, everyone the mod's carriers
    hold or have aboard is let go before the next tick, out of a cage or bed too, their orders dropped, and stands on walkable ground near there;
    so are the characters of offline players and of squads out of the world (`StoppedModHolds`).
  - `CharacterCold.ModClip = new ModClip(name, until)`: the character plays that clip, whatever its task, while the tick is at most
    `until` + 1 (`long.MaxValue`: until cleared). A seat's clip; a mod's handiwork, set every tick it works. `Name` is an ANIMATION record's
    name (a clip only a COMBAT_TECHNIQUE names is not found). Optional: `Start` (a tick) drives the clip's time from the elapsed game seconds
    since that tick times its rate so characters given the same start play in step (including over multiplayer `AnimationProxy`); `Rate` sets a
    flat playback rate in seconds of clip per game second, replacing the task's rate and the clip's `play speed` (negative or non-finite values
    count as 0); `Drawn = new ModClipPose(position, rotation)` sets a display-only world root pose (`CharacterSnapshot.DrawnPose`, replicated)
    while that clip is actively played, leaving simulation position, `CharacterSnapshot.Position`, collision, and the state hash unchanged
    (snapping cleanly when entering or leaving the pose, and interpolating between ticks while active; invalid or zero-length rotations are
    ignored).
  - `CharacterCold.CarriedTurret = new CarriedTurret(key, building) { Position, Yaw }`: the character is the gunner of a turret no building
    site holds, where the mod has it this tick, at efficiency 1, also in a fight.
  - <a id="shots"></a>`CombatSystem.ModShot(world, new ModBolt(shooter, target, from, direction, speed, range, damage)
    { Mesh, Turret, TracerLength })`
    fires a bolt in a character's name, for a gun the mod aims and times itself. It is that character's bolt: the game flies it, and its hit,
    friendly fire, XP, crime and relation rules are a crossbow bolt's, through the hit filters and observers (`CombatHitSource.Projectile`).
    The numbers are final (the mod applies its own deviation and height rules; `RangedFormulas` and `TurretFormulas` hold the game's).
    `Turret` makes it a turret's: the Turrets level, a player shooter's Assault and the target's alert, which puts the shooter on the
    target's engaged list until the mod calls `ModShotOver(world, shooter, target)` (it aims elsewhere or left its gun). It returns the
    bolt's number (the projectile snapshot's `Id`, the hit's `Sequence`), -1 when nothing was fired (a shooter or target missing or not
    alive, no direction or speed). No sound is played unless `ShootSound` names one of the game's turret shots. `TracerLength` (units)
    is the length of its [tracer](game/combat.md#bolt-visuals) instead of the game's 0.2 s of flight (a short streak for a bullet), carried to
    the projectile snapshot; display only, neither hashed nor saved. Serial phases; the bolt flies from the next tick and is not saved, as
    no bolt is.
    The rest of a turret's rules are there for such a gun too, each as the game's turret has it: `GunTarget(world, gunner, position, yaw,
    range, current)` chooses the target (the gunner's senses and Shoot At order, the engagement and `Turret` target score filters),
    `GunAim(world, target, muzzle, shotSpeed)` is the led aim point, `GunLineClear(world, gunner, target, from, to, reach)` the fire
    decision's line of fire, and `GunXp(world, gunner, seconds, reloading)` the gunner's XP. `CharacterCold.ModGun` (a key of the mod's own)
    makes the character a gunner wherever `Gunning` is asked while it mans no turret of the game; the mod sets and clears it.
  - `CharacterCold.Mod<T>()` and `SetMod<T>(state)`: a mod's own state of a character, by its type. It lives and dies with the character; the
    mod hashes and saves it.
  - `CharacterCold.Aboard = new CarrierPlace(carrier) { Walk }`, a class a mod may derive from: the character stands on a carrier's closed
    floor. It asks for no path and is not separated; its step shows only `Walk`. A fighter does not reach between two different floors.
    `MovementSystem.FailWalk` and `FinishWalk` end a walk the mod gives as a failed or finished path.
  - `BuildSite.Carried = new CarriedSite(carrier, local, turn)` and `Stowed`: a carried building. `BuildingRegistry.Move` and
    `Machine.MoveTo` move it, and `CombatSystem.MoveTurret` moves its turret. A stowed one has no doors and is left out of the drawn world
    (the mod draws it). Its machines wait, but its storage, its turret and its seat, used from its floor's height, and its bed are still
    used; one without doors keeps its fixtures (a bed), which the mod moves with it by `FixtureRegistry.RelocateBuilding(site)`, and whoever
    lies in the bed is the mod's to carry.
    `BuildingSnapshot.Carrier`, `CarriedAt`, `CarriedTurn` and `Stowed` publish it. A building placed on a carrier's open floor founds and
    joins no town, and a carried one is adopted by none and is on no town's power frame: its machines get no power but what the mod
    gives them after the production step. `ConstructionSystem.LeaveTown(world, site)` takes one that was in an outpost before it
    was carried out of it.
  - `World.CarrierSpaces` (`CarrierSpaces`): a mod publishes plain data after its step, in place of its last, and the engine reads it the
    next tick. `SetFloors(owner, floors)` gives its carriers' floors where they are: `CarrierFloor(carrier, position, rotation, height,
    areas) { Closed, Nodes }`, rectangles (`FloorArea`) at one height in the carrier's space. A walk to a point over a `Closed` floor fails as
    one without a path. A body getting up within 20 of a floor's height stands where it lies. An open floor is the player's own ground
    wherever it stands (no town's; within 10 of its height), and build mode places ghosts on it, square to the floor as it leans:
    interior furniture may stand there, and a
    turret on a floor with `Nodes` (`FloorNode`) of its type snaps to one. `SetLanes(owner, lanes)` gives the lanes its moving carriers sweep
    (`CarrierLane(position, rotation, half, way, reach) { SideMargin, HeightReach }`): a character in one, ahead of the body, steps out
    sideways at its top speed. `owner` is `CarrierId.OwnerOf(modId)`. `WorldSnapshot.CarrierFloors` publishes the floors.
  - What may be built on an open floor is the mod's to say: [placement rules](#placement-rules) see the floor's carrier
    (`PlacementAsk.Carrier`), and a rule's `Refuse` refuses what the mod does not carry, with its own text. The engine moves a carried
    building's place, storage and turret, not its collision, navmesh or interior.
  - `context.SetCarrierMotion(carrier, pivot, offset, turn)` (host thread, drawing only): the mod draws the carrier this frame off its
    simulated pose, turned by `turn` (world) about `pivot` and then moved by `offset` (a hull on the [drawn waves](#water-surface)). The
    characters it holds and those standing or lying on its floors (within 20 units of a floor's height) are drawn moved and turned with it.
    For one frame: set it in every frame callback while it lasts. The mod draws its own bodies and its stowed buildings at that pose itself.
  - A mod cuts its carriers away from view (a lower deck shown under an upper one) with `ModFrame.HiddenCarriers`
    ([interior view and camera](#interior-view-and-camera)).
  - `CharacterCold.PursuitPaused`: the pursuit leaves an attacker to the mod, which walks it and swings, as a basher's door does.
    `CharacterCold.Strike` (`RagdollStrike`, with `Obstacle`) throws a struck body from a moving box, and `CombatSystem.ModBlow` runs the
    crime, relation and alarm rules of a blow a mod dealt in a character's name (a run-down), as a punch's.
  - `RagdollSystem.Obstacles` (`MovingObstacles`): `Set(carrier, parts, ...)` adds a carrier's kinematic boxes to the ragdoll scene, which
    push and carry bodies; with `shifting: true` they are its second body, a part that shifts on it (a ramp). `SetUnrest` says how calm it is:
    calm, the bodies lying on it freeze onto it and ride it; a jolt, a tilt or the shifting part moving under them wakes them. A struck
    ragdoll passes through its striker a moment. `StaticTiles` streams terrain and building collision into a mod's own Bepu scene.
- <a id="order-takers"></a>**Order takers:** a system implementing `IOrderTaker` gets each tick's due commands before any system's `Inputs`,
  and the commands between ticks while paused, and returns those left (a carrier mod turns a move order to its driver into a drive). Serial;
  one that throws is stopped as its phases are. An order implementing `ICharacterOrder` (`Characters`, `WithCharacters`) follows the player's
  order rules as the game's do (`OrderGiver.Ordered`, `With`, the getting-up skip).
- <a id="snapshot-extras"></a>**Snapshot extras:** a system implementing `ISnapshotSource` publishes an immutable view of its own with each
  snapshot (`WorldSnapshot.Extras`, `Extra<T>()`), so the host draws it from the same tick as the characters.
- <a id="mod-containers"></a>**Mod containers:** a system implementing `IContainerSource` answers `Container(world, key)` (a fixture with
  contents) for keys of its own. Orders and windows reach such a container as any other. `Reaches(world, slot, key)` lets a character open it
  and move items in and out from where it is (one seated in the carrier), besides those within 60 of the fixture's `Position`.
- <a id="container-sections"></a>**Container sections:** `IContainerSource.Sections(world, key)` names the sections a mod's container has
  beside its main grid: `ContainerSection(name, width, height)`, the places a [mod window's item slots](#item-slots) show. The declaration
  alone gives a section's size; the `Inventory`'s own width and height are its main grid's (0 x 0 for a container of slots only). A section
  holds one item, one unit, of a footprint up to its size: one of the container's items (`Contents.Items`) with `Section` the name, upright
  (`Rotated` false) at cell 0, 0; dropping an accepted item on it swaps, as on an equipment slot. A mod that puts items in itself keeps to
  this. The game's own paths (the container window, its right clicks, Arrange, returns) use only the main grid and never show or take a
  section's item. `Refuses(world, in ContainerSectionAsk)` is the rule: the tick, key, section, item, moving character, `Use`
  (`StorageUse.Put` or `Take`) and the answer so far; null allows, a text refuses and is posted as the game's refusals are, "" refuses
  silently. Every container source is asked in system order about every mod container's sections, each handed the answer before it (return
  `ask.Refusal` to leave it). Asked wherever the player moves an item by hand: a lift (Take), a placement (Put; Take for the item a swap takes
  out), and each published frame for the preview of the item on the mouse (`Preview`: nothing moves). The same rule is asked about a mod
  container's main grid, the ask's section then named `main` with the grid's size (a lift, a placement, the item a swap takes out, a click that
  moves an item in or out; no preview), so a rule that knows only its own sections returns `ask.Refusal` for any other name. Occupancy and the
  footprint are the engine's: the rule decides only whether the item may go in or out. A throw keeps the answer and disables that source's rule for
  the world (hashed); a preview's throw only keeps the answer. The mover must have an inventory and stand within 60 of the fixture's `Position`, or
  `Reaches` it ("Out of trading range."); the container need not be open. An item on the mouse goes back when its container or section is gone; one
  whose place was taken goes to its mover's inventory, else the main grid, else the ground. Dropping on the ground needs the fixture's `Owner` to be
  the player's faction, as for any container. Item moves have no observer: a mod compares its inventory in its own phase.
  `ContainerSave.Write(inventory)` keeps each item's section; `ContainerSave.Read(text, inventory, factory, factionOf, sections)` puts the items of
  the listed sections back into them (the four-argument `Read` puts all into `main`). **Observed** (2026-12-07, macOS Metal, a scratch mod with six
  sections, Meitou and Faithful interface): drags in and out, swap, both refusals, a drop on the ground.
- <a id="ground-items"></a>**Ground items:** `World.GroundItems.Move(id, position, rotation)` moves a lying world item in place without picking it
  up and dropping it again (keeping its id, stack and ownership, with no fall animation; for moving platforms, conveyor belts, vehicles, carts or
  tidying mods). `World.GroundItems.Move(ReadOnlySpan<GroundItemMove>)` moves many items in one batch, bumping `GroundItems.Revision` once when at
  least one item changes pose and returning how many changed. Serial phases only (throws in a parallel phase or for non-finite position or
  zero/non-finite rotation); normalises the rotation and is a no-op when an item is already at that pose. `Move` replaces entries in
  `GroundItems.All`, so iterate by index or collect moves for the batch overload rather than calling `Move` inside a `foreach` over `All`. The new
  position and rotation enter `World.StateHash` and save files (`GroundItemSave` groups by the new zone and saves the drawn pose for dropped
  items); moves do not count as a change of contents for `GroundItems.Holds` or `GroundItemUnload`'s cleanup, and the host (`GroundItemSync`)
  redraws moved items at their new pose (re-laying a dropped item on terrain for yaw-only turns so it stays flush with the slope, or turning its
  initial laid pose by the 3D rotation delta, and updating picking and interior floor visibility). A system implementing `IGroundItemMoveObserver`
  hears `GroundItemMoved(world, in GroundItemMoved)` serially in system order after a single move or after all moves in a batch are applied
  (fault-isolated and hashed on fault via `SerialHooks`). Cost: zero when unused; when used, a binary search per moved item, and a tick with a
  move publishes the item list again for the host to diff without allocations. Engine API, not in the original.
- <a id="ground-types"></a>**Ground types:** `SystemBuildContext.Options.GroundTypes` (`Meitou.Simulation.Ground.IGroundTypes`) gives the
  ground type at a point. It reads the biome and overlay maps, or the floor material of a building. `Terrain(x, z, steepness)` gives the
  biome's slope type where the slope layer is drawn at least half and no dirt or road covers it. `GroundType.Ash` is Meitou's name for a type
  the original has without one ([audio](audio.md)): the Ashlands' floor and some gravel; a table by type needs its tenth value. The host's
  answer is safe on the simulation's thread; it is `PlainGround` without a host. `SystemBuildContext.Options` also has the host's ragdoll
  geometry and the synchronous-paths switch.
- <a id="moving-meshes"></a>**Moving meshes:** `context.Meshes` (host thread, from the mod's frame) shows meshes drawn this frame.
  `Draw(key, meshes, tint)` takes `ModMesh(file, transform)`. `DrawBuilding(key, record, transform, turret)` draws a building record
  (FCS type BUILDING) whole: its parts and materials as the game builds them. The game's turrets are such records, so a mod can draw one it
  carries; `turret` (optional) is the simulation's key for that turret, and the barrel is turned to where it aims. `DrawTurret(key,
  record, transform, angles)` (and with a `carrier`) draws a turret record the mod aims itself: `angles` are its parts' turns in radians
  in `TurretGun.Parts` order, as `TurretRig.Turn` fills them (given
  the turret's whole rotation when it leans, else its yaw). A key not drawn in a
  frame is gone. `Lamps(lamps)` shows `WorldLight`s (world space) this frame as moving lamps, in the list the characters' lanterns are
  in: each is lit by its own `Rule` (a `Night` lamp only by night), counts toward the renderer's lamp limit and casts the traced lamp
  shadows; lamps not shown again in a frame are gone, and nothing of them reaches the simulation. The meshes are real objects with
  motion vectors, drawn as loose
  pieces where the object renderer is off. `ModFrame.PreviousSnapshot` and `Alpha` let a mod draw between ticks. `Draw(key, meshes, tint,
  carrier)` and `DrawBuilding(key, record, transform, turret, carrier)` draw them standing on a [carrier](#carriers): while it is in
  `HiddenCarriers` ([interior view and camera](#interior-view-and-camera)) they are not drawn nor picked, as a building's floor above the
  viewed one, and still cast their shadows (as loose pieces they are left out). `DrawBuilding(key, record, transform, turret, carrier, site)` draws
  it as the building site `site` the mod draws in the engine's place (a stowed one): its parts that turn by themselves turn as that site's,
  by its machine's output and by the wind where it is drawn, a wind head in the drawn frame, and its lamps burn where it is drawn at the
  power its machine gives them, under the night rule of a building's lights outdoors. Cost: once a frame a carrier test per key.
- <a id="generated-sounds"></a>**Generated sounds:** `context.Streams.Play(stream, rate, at, volumeDb, reach)` plays an `ISampleStream`
  (mono, made on the audio thread) on a sound object of its own, heard to `reach` times the Sound range setting. `Move` and `Stop(fade)` act
  on it; `HeardDistanceSquared` measures from the ears. The main menu stops every stream (`ModStream.Alive` turns false).
- <a id="navmesh-shapes"></a>**Navmesh shapes:** `context.Navigation.Set(NavRuntimeShape)` puts boxes in the navmesh as a building's
  (walkable or obstacles), keyed per mod, and `Remove(key)` takes them out. The zones they reach are built again. After a reset (another world)
  `Generation` changes and the shapes are gone.
- <a id="terrain-patches"></a>**Terrain patches:** `context.Terrain` (API 5) reshapes the ground ([terrain patches](game/terrain-patches.md)).
  `Set(TerrainPatch)` queues a patch of raw heightmap samples under an id of the mod's (prefixed with the mod's id), in place of the mod's
  patch of that id; `Remove(id)` queues its removal. The world applies them at its next tick, or before the next frame while paused. `Ids`
  and `Find(id)` read the mod's patches in force; a loaded save brings its patches back, so a mod reads them rather than keeping a list.
  `ReadSamples` and `HeightAt` read the ground with every patch in force, `ReadBaseSamples` and `BaseHeightAt` as the world was made.
- <a id="map-patches"></a>**Map patches:** `context.Maps` (API 6) paints the world's maps ([map patches](game/map-patches.md)): the ground paint,
  the biomes, the areas, and per-zone static-content suppression (`MapKind.Clear`, composed by bitwise OR with `MapPatch.ClearFeatures`,
  `MapPatch.ClearBuildings`, and `MapPatch.ClearAll`). `Set(MapPatch)` queues a patch under an id of the mod's (prefixed with the mod's id), in
  place of the mod's patch of that id over the same map; `Remove(kind, id)` queues its removal. The world applies them at its next tick, or before
  the next frame while paused. `Ids(kind)` and `Find(kind, id)` read the mod's patches in force; a loaded save brings its patches back.
  `SetOrigin(zoneX, zoneZ)` and `SetOrigin(zoneX, zoneZ, cameraShiftX, cameraShiftZ)` shift the virtual zone origin for continuous foliage seeds
  and world-space shaders, holding back tick-ahead so the optional camera shift lands atomically on the same frame; `Origin` reads the active
  origin.
- <a id="world-shift-and-hibernation"></a>**Building hibernation and coordinate shifts:** `BuildingRegistry.SetHibernated(world, site, hibernated,
  position)` parks a player building off-map while preserving its exact `Id`, `Town`, `Parent`, and machine storage across saves (`meitou
  hibernated` and `meitou hibernated y`, written only while true). Hibernated sites leave rendering, navmesh, fixtures, power grids, crafting,
  build gizmos, and shops, and an outpost whose non-destroyed sites are all hibernated hides from `OutpostView` and refitting while remaining in
  `BuildingRegistry.Towns`. `OrderQueue.ShiftPoints(delta)` shifts queued move points, and `WorldShift.ShiftCoordinates(world, deltaXz,
  groundHeight, shiftBuilding, shiftUnloadedPlatoons)` shifts non-hibernated runtime buildings, outposts, characters (preserving active paths and
  invalidating stale in-flight path replies), squads, loaded platoons, and ground items in serial phases.
- <a id="world-objects"></a>**World objects:** `AddWorldObjects(pick)` gives the nearest of the mod's objects along a pick's ray
  (`UiWorldObject(id, name, position, t) { Quick }`). For a right click's target and the pointer it competes with the game's own targets: its
  menu has the rows mods add through `AddMenuVerbs` for a `UiMenuTargetKind.ModObject` target (`Id`: the object's, `Record`: the mod's id),
  and `Quick` is a quick click's action. For a left click (`UiPickPurpose.Select`) it is selected as a building is, and `AddObjectPanels`
  gives its panel (`UiObjectPanel`: name, lines, status, Condition bar; null once it is gone). `AddWorldPress(press)` takes a right press on
  the ground before the game's move. `context.Interface.MoveSelection` and `OpenContainer` act as the ground's and a container's right click (`OpenContainer` with a player building's site id opens its machine's inventory as its Inventory row does).
  A press taken this way is the mod's to the release: the game gives no move and no steering, so a mod follows a right drag with its frame
  (`ModFrame.Held(MouseButton.Right)`, `Pointer`, `MovePoint`) and gives the move itself on the release.
- <a id="formation-moves"></a>**Formation moves:** `MoveOrder.Points` (init, a dictionary by character) gives some of the order's characters
  points of their own: each walks to its point and draws no scatter, the rest scatter around `Target` as without it, and the one order keeps them
  in one speed group, as a right click does. A prisoner's order waits in its queue with its own point. `MoveOrder.Facings` (init, a yaw in
  radians, `atan2(x, z)`, by character) turns each listed character to its yaw when its walk arrives; the rest keep the way they walked. Facings
  are not saved. Engine API, not in the original.
- <a id="squad-formation-slots"></a>**Squad formation slots:** `SquadFormationSlots(squad, slots)` (a command, `context.Enqueue`) gives a squad's
  followers stations of the mod's: each listed member keeps station at its slot, in the faction formation's frame (X behind the head, Y across,
  world units; turned with the head's heading as the faction's slots are), instead of the faction formation's; the head and members not listed
  keep the faction formation's. Followers use it while they follow the head (a Follow order on the leader, a squad mate's follow). Null or empty
  slots give the faction formation back; a slot not finite refuses the command; at most 256 slots are kept. Not saved: a mod sends it again after
  a load. Beside a standing head a follower at a mod's slot walks on to within 2 of it (`MovementSystem.ModSlotSettle`, at 10) where the
  original's follower stops within 20 of its aim, so a tight shape closes round the head instead of resting a stand-off short of its places.
  Engine API, not in the original.
- <a id="mod-windows"></a>**Mod windows:** `AddWindow(id, layout, bind, action)` registers a MyGUI layout window. `bind` gets
  `UiWindowBind` (bindings, screen size, UI scale, `SpeedText`) each draw, and `action` gets the widgets' events. `context.Interface.OpenWindow`,
  `CloseWindow` and `IsWindowOpen` work it; a throw closes it. In `bind`, `bind.Place(name, x, y, width, height)` puts the layout widget of
  that name at a rectangle in layout pixels (UI scale 1) from the top-left corner of its parent widget (a window's direct child: of the
  window's inside), whatever the layout says: it follows the window when dragged and the UI scale (`UiBindings.LocalPositions`; `Positions`
  are screen rectangles and `RelativePositions` are keyed by widget instances, which a registered layout does not keep). `bind.Hide(name)`
  leaves a widget out, so a layout holding a pool of rows, frames or labels shows the ones placed. `bind.TextSize(text, font, textScale)`
  measures a line in a font resource (default the standard text's), in layout pixels. `bind.Line(new UiWindowLine(from, to, colour) { Width,
  Anchor })` draws a straight line over the layout's widgets and under the item slots, from the window's or `Anchor`'s corner.
  A `TabControl` (skin `Kenshi_TabControl`) with `TabItem` pages works as in the game's windows: a click on a tab opens its page, a hidden page
  has no tab, and a tab's caption is the page's `Caption` or the bound text `<control>@tab<i>`, cropped where it does not fit (shortened with
  "..." with the control's property `Ellipsize` `true`). `bind.Tab(control)` is the open tab's index
  among those shown and `bind.SelectTab(control, index)` opens one; every tab control opens on its first tab with the window. Lines and item
  slots are not widgets of a page: a binding declares them for the open tab only.
  A list or combo box keeps the number of the row clicked last and lights that row over `Bindings.SelectedItems`, also once its rows have
  changed. `bind.SelectItem(list, index)` lights the row the mod means instead (-1: none).
  **Observed** (2026-12-07, macOS Metal, a scratch mod): placed and hidden pooled widgets and lines following a dragged window.
- <a id="item-slots"></a>**Item slots:** in a window's `bind`, `bind.ItemSlot(new UiItemSlot(key, section, x, y) { Anchor, Cell, Tint, Frame,
  FrameWidth })` shows a [container section](#container-sections) as a slot, declared again at each binding (any number, changing with what
  the window shows). `x`, `y`: its top-left in layout pixels (UI scale 1) from the window's top-left, or from the layout widget `Anchor`
  names. Its size is the section's in cells of `Cell` layout pixels (0: the game's cell, `bind.ItemCell`, 25 in the stock game); its item is
  drawn centred at that size, an item on the mouse at the game's. It is drawn with the game's slot skin, item cell and item tooltip; `Tint`
  (RGBA) is laid over the cells while empty and `Frame` (RGBA, `FrameWidth` 2) is a border outside them, for a slot that must be filled. A
  caption or a panel behind a slot is a layout widget placed with `bind.Place`. The item moves by drag and drop as in the inventory windows,
  to and from any item window, a squad portrait or the ground, with the placement highlight where the section takes the held item
  (the world's answer, a frame or two late); a right click on it or with a slot window open does what it does in the game. The mover is the
  inventory window's character, else the first selected; with neither nothing moves. The world publishes the shown containers' sections
  (`WorldSnapshot.ContainerSections`) one snapshot after a slot is first declared. Mod windows are MyGUI windows in both interface modes; a
  native panel (`MeitouUi.AddPanel`) has no slots.
- <a id="ground-effects"></a>**Ground effects:** `GroundEffect(point)` names the particle system of the ground's own dust there, what a
  footstep on that ground kicks up (null under water, on a building's floor, where the ground has none, or with the Dry ground effect off). A
  mod plays it as any effect (`PlayEffect`), on an anchor with `.Lit()`: the particles are then lit by the scene as dust and spray are, not by
  their own colour alone. The effect API does not cull: a mod leaves out what the camera does not see (`ModFrame.Project`).
  `EffectAnchor.Tracked(name, at)` is a point keyed by its name, so a kept effect follows a moving point.
- <a id="ground-marks"></a>**Ground marks** (host thread, from the mod's frame; drawing only): `PressGround(at, along, length, width,
  depth = 1, kind = TrailKind.Press)` presses a mark into the ground under `at`, as the characters' feet and bodies do with the Ground trails
  setting on ([render-terrain](render-terrain.md#ground-trails)): `length` units along `along` (world x and z) and `width` across it, each up
  to 64. `Press` is a print with round ends, `Drag` a furrow whose ends fade so that the next one joins it, `Plough` a print swept along,
  heaped at its front; `Imprint`, a character's own mesh, is refused. `depth` (0 to 1) is a share of a full mark's 12 cm, taken times the
  softness of the ground there: a mod need not ask what the ground is. The mark wears away, and is lost when the camera leaves it, as the
  characters' are. False when not made: the setting off, hard ground, water, over 2.5 units above the terrain (a floor, a roof), over 240 from
  the camera's target, a value not finite or out of range, or the 256 marks all mods together have a frame used up (the characters' are not
  counted). Both backends. **Observed** (2026-12-26, macOS Metal): furrows and prints on sand and ash, none on rock, a raised floor or under water.
- <a id="water-surface"></a>**Water surface** (host thread, drawing only): `WaterSurface(point)` is the height of the drawn water over a
  point, its level plus what the open waves lift it by there now ([render-water](render-water.md) "Open waves"), so a mod draws its floating
  bodies on the waves the player sees; the level alone where the water is flat (the Faithful water, inland). The simulation's water is flat:
  nothing saved or hashed may depend on the answer. `WaterAt(point)` (`WaterSample`) gives the height with how far the open waves carry the
  surface sideways there (its change from frame to frame is the water's sideways motion) and how far it folds, 1 − the Jacobian of that
  motion (the measure their whitecaps come from, [render-water](render-water.md) "Open waves"): 0 on a flat or gently sloping sea, rising as
  a crest sharpens, 1 where the surface folds over; and the way the open waves travel (`Heading`, a unit vector); no drift, fold or heading where the water is flat. `LayWaterFoam(from, to, radius, strength)` lays foam on the Meitou water in a capsule,
  which stays where it was laid, looks as the water's own foam and fades in about half a minute ([render-water](render-water.md#laid-foam)):
  laid each frame behind a moving body it is a wake. Within about 90 m of the camera's target, 64 capsules a frame; false when not laid.
  Effects play on both backends (`GameMods.UpdateModsFrame` in the Vulkan and the Metal loop).
- **Key actions:** `AddKeyAction(name, label, pressed, defaults)` (`ModKeyAction`, `src/Meitou.Game/Host/Input`) adds an action the player binds
  like the game's: a row `label [mod name]` on the settings' Controls page after the game's rows, in load order, rebound there as theirs are
  (a key taken from another action, the game's or a mod's, leaves it, with the same notice; Delete or Backspace unbinds). At start the game's
  bindings are laid first (the player's saved ones included), then each mod action's saved keys, in load order, then the `defaults` (keys
  `Key.G`, buttons `MouseButton.Button4`) of the actions with nothing saved, in load order; a key another action of the general key map
  holds by then is left out with a log line unless the player explicitly shared it. Defaults and returning mods do not take a chosen key
  (build mode's map is not a conflict: [build map](game/ui-input.md#4-action-table)). Escape, F6, Alt, Ctrl and Shift as
  defaults refuse the mod; Insert (the console on the Vulkan host), Delete and Backspace (the page's unbind keys) are left out with a log
  line, and the page refuses them for a mod's action as reserved. Restore defaults lays every action's defaults again, logging those left
  out. The player's changes are kept in `meitou.user.json` beside the game's (`modBindings`: mod id, `name`, keys as in `bindings`; a `!`
  prefix marks a deliberately shared key, an empty value unbinds): an action whose keys were not set on the page since the start keeps its
  entry (none stays none, even when a saved key was left out); one set there (rebound, unbound, or its key taken for another action) is
  written as its keys, or dropped when they are the mod's defaults in any order without explicit sharing. Restore defaults drops them;
  a running mod's entries for actions it no longer has are dropped while it still has a
  key action (a mod updated to have none keeps them); a mod not running keeps its entries; and `modBindings` is not written while it is empty.
  A key a mod's action took from a game action stays off that game action after the mod is removed, as the game's own saved bindings say. A
  press reaches it only when the game view gets the key: not while a text field, the console, the settings, the inspector or the interior
  editor has the keys, nor over the title or a loading cover; it does arrive under a window without text input, with the F10 menu open while
  it takes no text, in the character editor, and for the mouse's extra buttons in photo mode, as the game's own actions do; a numpad key bound
  to one is not the cinema camera's. On the Metal host F7, F8, F11, F12 and Print Screen are the view's own keys and never reach an action.
  A plain binding is one key or button, as the game's own bindings are in Meitou: the action fires whatever Shift, Ctrl or Alt is held, and the
  press tells which in its context. An action may also take chords (`KeyModifiers`): a mod's as a default
  (`Binding.Of(Key.P).With(KeyModifiers.Ctrl | KeyModifiers.Shift)`), and a mod row or a game key row (not Select or Command, the pointer
  buttons) on the Controls page by its key pressed with the modifiers held (a modifier alone waits). A chord fires only with exactly its
  modifiers held. A chord of an action read on the control tick (a mod's, and the game's camera, time, speed, floor, save, screenshot,
  stats, highlight, Edit HUD and quit keys) takes its key going down that way before photo mode, the interface's keys and the other
  bindings (Ctrl+Shift+P is not photo mode's P, Ctrl+J not Rescue's J), and while that key stays down no plain binding of it fires; in build
  mode it yields to a build key's chord. A chord of an action the game handles on key-down (the windows, orders, squad selection, build
  mode's keys, settings, debug menu, hide interface, photo mode, chat, players, rotate item) is matched there instead: a plain binding of
  the key gives way to a chord another action of its key map holds, and fires with modifiers held when none does (Shift+1 still adds the
  first member). A chord is not taken while a text field has the keys, over the title or in photo mode. It is saved as `Ctrl+Shift+P`
  (modifiers in any order when read), in `bindings` for a game action. The host's own
  combinations never reach the bindings: Alt+Enter, Alt+F4, Shift+F9 and its Ctrl+F9 alias, Ctrl+C, Ctrl+V and Shift with F1, F2, F11 or
  F12 are left out as defaults with a log line and refused on the page; on the Metal host a chord of F7, F8, F11, F12 or Print Screen never fires. **Observed** (scratch
  program on `InputBindings`: laying, taking, resolving against photo mode's P, saving and reading back); the hosts' key path and the Controls
  page not run.
  Once per press, also while paused, `pressed(ModKeyContext)` (the `Snapshot` on screen, `Selected`, `Tick`, `Enqueue`, and `Ctrl`, `Shift`,
  `Alt`: either key of each held as it was pressed, so a mod can give Ctrl+key its own meaning) runs on the host thread at the control tick,
  so it must not touch the world, must not block, and queues commands for gameplay; `action.Held` is its state at the last control tick, for
  host-thread readers. A throw is logged with the mod id and the name and that action gets no more presses.
  `action.After = InputAction.ToggleSneak` (set in `Initialize`) puts its Controls row right after that game row (mod rows after the same row
  in load order; null, a mod action or a hidden row: after the game's rows). `action.Keys` reads its keys now, and `action.Rebind(keys)` binds
  it from the mod's own window on the host's thread as the page does (each key taken from the other actions of its key map, chords allowed,
  none unbinds, kept in `meitou.user.json` as the page's change); it answers false and changes nothing before the bindings take the actions or
  for a key the page refuses. A key capture ("press a shortcut") reads the next key through "Interface keys".
  `name` (1 to 48 letters, digits, `_ . -`, unique within the mod) keys the saved keys; a bad name, or a label that is empty or blank, over 48
  characters or on more than one line, refuses the mod. The actions are numbered `InputAction` from `InputBindings.FirstModAction` (1000) in
  load order, for this session only. Without key actions the bindings, the page and `meitou.user.json` are the game's. Engine API, not in the
  original.
- **Frame:** `AddFrame(frame => ...)` on `ModContext` calls the mod once a frame on the host's thread, after the combat hit feed and before the
  frame is drawn (not over the title; also under the character editor, `IsOpen("editor")`), with `ModFrame`:
  `Snapshot`, `Tick`, `Selected`, `Shown` (the HUD's character), `Hovered` (under the
  pointer), `Pointer`, `Ctrl`/`Shift`/`Alt` held now and `Highlight` (the game's Highlight key), `Highlighting` (its view shows: held, or toggled on with the Highlight toggles setting), `Paused`, `Speed`, `ScreenSize`, `UiScale`,
  `UiVisible`, `CameraEye`, `CameraTarget`, `Project(point)` (a world point's screen pixel, null behind the camera), `Held(button)` (a mouse
  button held now), `MovePoint(pixel)` (the floor or terrain point a right click there sends the selection to, null for none), `OpenScreens` and
  `IsOpen(id)` (the game screens' layout ids), `Bindings(action)` (the player's keys for a game or mod action) and `Notify(text, error)` (the
  interface's notice line). What holds the player's input, so a mod knows when to yield: `TitleOpen`, `BuildModeActive`, `ContextMenuOpen`
  (the right-click menu), `DialogueOpen` (a conversation shown) and `ActiveDialogue` (its `ConversationView` from the shown snapshot, null
  without one), `Steering` (the right-button drag steering the selection), `PhotoModeActive`, `ModalOpen` (a modal screen or the console)
  and `TextInputFocused` (an interface text field or the chat, the console, or photo mode's name entry). The world around a point:
  `Weather` (the weather now, `WeatherState.Clear` before any), `SurfaceWetness` (the rain's wetness of the surfaces, 0 to 1; 0 without a
  GPU), `RegionNameAt(point)` (the weather region's name there, null outside any or before the weather loads) and `IsInteriorAt(point)`
  (`InteriorAt(point)` below is not null). **Verified** by `ModFrameInputStateTests`, `ModEnvironmentAndBuildingTests` and
  `ModUiStatsDialogueTests` that these are public and read-only; their values not run in the game. Under the editor
  **Observed** (Windows, Vulkan offscreen and `--no-gpu`: a mod counting its frames under the character editor). Reads are live; the interior view and camera properties below change view state, not the world. A tick may be in flight, so the callback must not touch the world (commands through
  `Enqueue`), must be cheap and must not keep the frame. A throw is logged, drops that mod's frame and graphics holds, and the callback is not called again. A key action's
  `ModKeyContext.Frame` is the same view at the press. Engine API, not in the original.
  - <a id="interior-view-and-camera"></a>**Interior view and camera** (`ModFrame`, an underground place's view; the original has none):
    `ViewedFloor` (get and set, PageUp / PageDown's floor, clamped as the keys are), `ShownFloors` (read-only view of the buildings in the interior view by
    placement id, with the floor each shows), `InteriorAt(point)` (`ModInterior`: the building whose hull holds the point, the floor there,
    its bottom and top floors, `Cavernous`, its footprint's centre and radius; null outdoors). `HideSurfaceOutside` (a placement id, or null):
    each mod holds its own value (setting null releases only that mod's hold without clearing another mod's; a faulted mod or a save load clears it).
    While the last held building that is open in the interior view (viewed, furnished or held open) is active, the main view draws no terrain,
    foliage, sky, water, reflection or weather particles, skips objects outside its footprint or above its roof (keeping the building's own parts
    and furniture), clears to black, and ground picks pass through the terrain (shadow passes unchanged; both Vulkan and Metal share `WorldFrame.Draw`).
    `CameraBounds` (`ModCameraBounds`: centre, radius, minimum pitch in degrees, maximum boom; or null): per-mod hold with the same stacking and
    cleanup rules; the strategy camera's pivot, pitch and boom are pulled back within them each step, zoom and pan working inside (the free camera
    is not bounded). `HiddenCarriers` (a set of [carriers](#carriers); empty for none): per-mod hold with the same stacking and cleanup rules, the
    hidden carriers being every mod's together; what stands on their published floors (over a floor's rectangles, from 2 under its height to 18 over
    it) is treated as what stands above a building's shown floor: its characters, ground items and player buildings (carried or only standing there)
    are not drawn or picked, nor a mod's [moving meshes](#moving-meshes) drawn on them (still casting their shadows, as a building's floors above the
    viewed one do), and move clicks and build ghosts pass through those floors to what lies below (a ship's lower deck while its upper deck is cut
    away). Display only. Cost: once a frame the sets' union, the hidden floors and a test of each player building against them; per character, ground
    item and drawn building a count check while none is hidden, else a set lookup and a test per hidden floor. Scene dimming uses
    `context.Graphics.Override("Exposure", ...)` and `Override("Meitou: Adaptive exposure", 0)` without Harmony.
  - <a id="object-outlines"></a>**Object outlines** (`ModFrame.Outline(objectId, colour)`, Meitou only): outlines a building, furniture piece or
    container for this frame as the selected building is outlined ([hover outline](game/ui-input.md#hover-outline)), through walls, with its
    seen parts tinted (unless the player turned Outline tint off). The id is its placement id: `ContainerSpot.Id`, `BuildingSnapshot.Id`, a
    level building's key, a town layout piece's
    `<house key>/<index>` (`<house key>/exterior/<index>` outside, `PlacedMesh.PieceId`); a bed's or seat's fixture id less its
    `@bed`/`@seat` suffix names its building. `colour`: rgb 0 to 1, alpha the outline's strength 0 to 1. Kept one frame (cleared before the frame callbacks), so a mod asks every frame it should show; a repeat replaces
    the object's colour. Shown where the hover outlines are (not in the free camera, saved pictures, with the interface hidden), whatever the
    Building outline setting; only what the main view draws gets one (furniture of a closed building seen from outside does not). Uncut at any
    floor, so every object of one colour shares one mask. Rejected (logged once per mod and problem): no id, a channel outside 0..1, outside a
    frame or key callback, more than 512 objects a frame. `WorldSnapshot.TheftContainers` names the containers a take by the player's faction
    would steal from ([theft](game/carry-loot.md#theft-and-witnesses)). **Verified** by `ModOutlinesTests` (lifetime, replacement, rejection,
    the masks' grouping, piece ids) and `TheftContainersTests`.
- <a id="stats-panel-content"></a>**Stats panel content:** `AddStatsContent((character, controls) => ...)` on `ModContext` is called each time
  the Faithful interface's stats screen (the MyGUI layout, `StatsWindow.AddStatsContent`) builds its controls for a selected character, after
  the game's stat columns and description: the character's id and the screen's `UiControl` list, to add to or change. Contributors run in
  load order on the host thread; a throw is logged with the mod id and that contributor is not called again. The Meitou HUD's stats window
  (`MeitouStatsWindow`) draws no `UiControl`s and does not call it. Display only. **Verified** by `ModUiStatsDialogueTests` (order, a
  throwing contributor); not run in the game.
- **Squad AI tab options:** in `Register`, `registration.AddSquadAiOptions(context => options)` adds tick buttons to the squad overview's AI
  tab, after the game's own and above Follow Formation; the tab's lines shrink to fit. The source runs on the host thread on every layout pass
  while the tab is open, so it must be cheap; a tick may be in flight, so it must not touch the world. It gets `UiSquadAiContext` (the
  `Snapshot` on screen, `Tick` read when asked, `Enqueue`) and returns `UiSquadAiOption`s: caption, tooltip, whether it shows ticked, and the
  press. The option's state is the mod's own: a press queues a command, its system applies it in a serial step and saves it (`IModSaveData`),
  and the system publishes the value (a volatile field, set again after a load) for the source to read. A source that throws, or returns an
  option without a caption or press, is logged once and dropped for the session; a press that throws is logged.
- **Building panel buttons:** in `Register`, `registration.AddBuildingActions(context => buttons)` adds button lines to the panel of a selected
  building, placed piece or piece of furniture, after the game's own stats lines (Open/Close, Security, Open to public), one line each, highest
  `Priority` first (`new UiBuildingAction(...) { Priority = 10 }`, default 0), in registration order within a priority (mods in load order), so
  several mods share the panel. Each is drawn as the game's own neutral action lines are (the button across the line, its caption in the panel's
  main colour; in the Meitou HUD's scrollable action grid, full-width when its caption does not fit half a column). The panel holds about six
  lines at the stock layout and 1080 pixels, the building's own included; lines past its lower edge are reached by scrolling the panel, as
  character panel lines are, so keep to one or two. The
  source runs on the host thread whenever the panel is arranged, which while a building is selected can be every frame (each tick, each mouse
  move, at least 20 times a second), so it must be cheap and read only its context; a tick may be in flight, so it must not touch the world.
  It gets `UiBuildingContext`: `Building` (`UiSelectedBuilding`: `Instance`, the key the simulation
  knows it by and `world.Player.InspectedBuilding` holds; `Record`, its record's string id or null; `SiteId`, the player's building id or null;
  the panel's `Name`, as shown after the mods' text sources (`Record` names the building for certain); `Owned`, whether the player's faction
  owns it, as the game's own buttons show), the `Snapshot` on screen, `Tick` read when asked, and `Enqueue`. It returns `UiBuildingAction`s (caption, tooltip or null, press); return none to add nothing for that building.
  Captions and tooltips go through the translation catalog, as the game's own (a text the catalog lacks shows as given). A press plays the
  panel's click and runs only while the building it was shown for is still selected and still exists (the game's own buttons' check); it changes
  the world only by queueing commands, which the mod's system applies in its serial `Inputs` step (`Instance` names the building). By then the
  building may be gone, sold or dismantled (a press in the same frame as the game's Dismantle), so the system checks that `Instance` still exists
  and still qualifies before acting. A source that throws, or returns a
  button without a caption or press, is logged once and dropped for the session; a press that throws is logged. Without a source the panel
  is as before. Engine API, not in the original.
- **Shown text:** in `Register`, `registration.AddText(context => text)` changes text the game shows, without changing the game's data:
  `ShownTextContext` (namespace `Meitou.Localisation`) gives its `Kind`, its `Key`, the `Text` so far (the game's, or an earlier mod's), a
  `Tag` and a `Field`, and the game's own text before any source (`Original`); return the text to show, or null or blank to keep it. Several mods chain in load order, each getting the last one's text, so a
  translation and a mod that tweaks a few words stack. The player's machine translation, when on, comes after every mod and leaves a text a
  mod changed alone ([localisation](formats/localisation.md) "Machine translation"). The kinds:
  - `Message`: a text the code asks the translation catalog for ([localisation](formats/localisation.md) "UI strings": captions, HUD lines,
    menu verbs, notices, tooltips' rows, the simulation's messages). `Key` is the English source text (`msgid`; a plural message's English form for its
    number, a layout caption as the layout writes it), placeholders such as `{1}` still in it, and `Text` that text in the player's language; `Tag` is the
    message context (`msgctxt`, "" none). Keep the placeholders: the values are put in after the mods' text. The game passes other text
    through the same lookup too (numbers, names, text it built, and sometimes a text it already looked up, your answer included, as
    it is or formatted or in capitals), so answer only the keys you know and return null for the rest. Text the game shows without asking
    the catalog is not asked.
  - `Record`: text a game record gives, wherever the game shows it: item, building, research, race, faction, town, body part, start and
    biome names, descriptions and the other texts records carry, in windows, tooltips, menus, the map, notices and dialogue (a faction's name
    in a notice or in a line's `/TARGETFACTION/` is asked here). `Key` is the record's string id and `Field` which of its texts: `name` for its
    name, else the record's own field (`description`, `unexplored name`, `display name`...). `Text` is in the player's language when a translation
    renamed it. `Tag` is the item's code-mod tag (`ItemInstance.ModTag`) where the game shows one item, so a mod can name one tagged item alone;
    "" otherwise (`TagOf(modId)` reads a mod's own mark, `Tags` all of them). A character, squad or place still called by its record's name is
    asked here as that record's `name`. Names are put on one line
    and cut to 80 characters; the tooltip lines' context keeps the game's name.
  - `Name`: a name of its own rather than its record's, where the game shows it: a character's (rolled from a name list, or given by the
    player), a squad's, an outpost's, the player's faction's once he renames it. `Field` says what it names (`character`, `squad`, `outpost`,
    `faction`, `place`), `Key` is the record it was made from ("" none). Put on one line and cut to 80 characters.
  - A character's name, asked as either kind, also says which character and where: `Character` is its lasting id's value (Character ids,
    below; 0 when no mod has given it one, and for every other text) and `Place` a `ShownPlace`: `Label` (above its head), `Squad` (the squad
    bar and lists), `Panel` (its own panels: the status panel, inventory, stats, the jobs list), `Window` (trade, slaves for sale, crafting,
    prospecting, faction information, a confirm), `Tooltip`, `Menu` (the right-click menu's title), `Notice` (notices, floaters, the event
    log), `Dialogue` (the conversation window and log, bubbles, choices, a name a token fills in), `Unknown` otherwise. So a mod gives one
    character a title ("Captain {n} of Stoat") by giving it a lasting id, keeping the title under that id and answering for that `Character`
    in the places it picks; every other character's name is untouched. A name passed only as text (a crafter in a tooltip) has `Character` 0.
  - `DialogueLine`: a dialogue line's text, in speech bubbles, the conversation window (the line, the choice buttons and the log) and the
    message log. `Key` is the line's record string id and `Text` the text it was given (one of its texts, picked as the game picks it), before its
    tokens: return a text with the tokens you want (`/YOURNAME/`, a word swap's `/NAME/`), and each takes the value the game's own text got for
    the token of that name (in order; a token the game's text did not have is empty, unless a mod's dialogue token gives it: below). A word swap's line is asked too, under its own id. The
    game's text still decides everything: whether a choice is offered, how long a bubble stays, the dialogue log. A character's name built from
    tokens is not asked; the names tokens fill in (`/MYNAME/`, `/YOURNAME/`, `/TARGETFACTION/`, `/PLAYERFACTION/`) are asked on their own, as a `Record` or `Name`.
    A source added with `AddText(source, dialogue: true)` is also told who says the line to whom: `Dialogue` (a `ShownDialogue`, null for
    every other kind and while no source asked for it) has the `Speaker` and `Listener` (each a `DialogueParty`: lasting id value `Character`,
    0 when no mod gave one; the CHARACTER `Record`; its `Race` and `Faction` string ids; `Player`; `DialogueParty.None` for a line said to
    no one), the conversation's `Event` number and the DIALOGUE `Root` it runs ("" none). From then on every source's answer for a line is
    kept per text, speaker, listener and conversation rather than per text, so one line can read differently for two speakers; two characters
    alike in all of these (no lasting id, the same record, race and faction) share one answer, so a mod that tells single characters apart gives
    them lasting ids. While no source asks, lines are asked and kept once per text as before.
  - Dialogue tokens of a mod's own: in `Register`, `registration.AddDialogueToken(context => text)` is asked for a `/NAME/` in a dialogue line
    as shown that the game gives no value (not COST, MYNAME, YOURNAME, TARGETFACTION or PLAYERFACTION, and no WORD_SWAPS record of that
    name), whether the line's data or a text source put it there, in bubbles and the conversation window alike. `DialogueTokenContext` has the
    `Token` name, the record string id of the `Line` whose text holds it (a word swap's line for a token inside one) and the `Dialogue` as
    above. Resolvers are asked in load order and the first answer that is not
    null is the token's text (so name a mod's tokens after the mod); none: empty, as the game shows it. Display only, like the text sources:
    the game's own text, which decides how long a bubble stays and whether a choice is offered, keeps the token empty. A resolver runs each
    time a line with such a token is said, on any thread, one call at a time, so it reads only its context and the mod's own state; one that
    throws is reported once and dropped. With none, dialogue costs one more check per line.
  Display only: records, saves, the state hash and every decision keep the game's text. The answer for a kind, key, text, tag, field, character and
  place (and a dialogue line's `Dialogue` while a source asks for it) is kept until `registration.RefreshText()`, which a mod calls when its answers change (a word learned, an item identified, a save loaded whose state its
  answers read); text already handed out (a line said, a notice posted) keeps what it got. So a source runs once per text shown, not per frame,
  but it may be asked on any thread (messages and dialogue are made on the simulation's threads), one call at a time (other text waits meanwhile, so
  keep it quick and never wait on the game): read only the context and the mod's own state, safely across threads. Texts other than names are cut to 4,000 characters. A source that throws is reported once
  and dropped. With no source, text shows as before at the cost of one check per lookup; with one, a shown text costs one dictionary lookup
  after its first time. Engine API, not in the original.
- **Building panel bars:** in `Register`, `registration.AddBuildingRows(context => bars)` adds bars to the medical-bars column of a selected
  complete building, placed piece or piece of furniture, right under its Condition (and a farm's crop bars), drawn as the Condition bar is.
  Each `UiBuildingRow` has a name on the bar, a fraction (0 to 1, clamped) for how full it is, a number-column value ("" none) and a tooltip
  or null; texts are shown as given, put on one line and cut to 80 characters. At most 6 bars from all sources together, in registration
  order (the rest left out, logged once per extension). The source gets the same `UiBuildingContext` as the buttons and the same rules (host thread, possibly every frame, cheap, never
  touches the world). A bar may set `Press` (a click on the bar runs it) and `Step` (square - and + buttons at its right end run it with -1 or
  +1, Shift+click -10 or +10), both on the host thread while its building is still the one selected, in both HUDs; a bar with neither only
  shows state. A source that throws, or returns a bar without a name, is logged once and dropped
  for the session. Engine API, not in the original.
- <a id="item-picker-categories"></a>**Item picker categories:** `AddItemPickerCategory(record, category, subCategory = "")` puts an item
  record under a category and sub-category of the mod's in the debug menu's item picker (F10, Items), in place of the game's grouping by
  record type and `item function`; nothing else reads it (traders, the item's behaviour and the exports keep `item function`). The names
  are shown as given (the mod translates them; a `|` becomes `/`). New categories follow the game's in the order first named, several
  mods share one by name, and a record named again takes the later answer. **Observed** (2026-12-07, a scratch mod: a category with two
  sub-categories and a record without one).
- **Rendered item icons:** an item whose record has `auto icon image` and a `mesh` but no `material` is drawn with the mesh's first
  submesh's script material for every submesh (diffuse, normal map, `diffuse vertexcolour`), back faces culled: the triangles must wind
  counter-clockwise seen from their normals' side, as the game's meshes do. A mesh wound the other way is lit from behind and comes out
  black, though the world's mod meshes (`context.Meshes.Draw`), which are not culled, show it right. **Verified** (2026-12-07: a mod's
  meshes whose every triangle wound clockwise against its normal drew black; the same meshes with the index order reversed drew lit and
  textured, `meitou-tools icons`). **Observed** (same day, three sessions): these icons were drawn again in each session and none was in the
  data folder's saved `icons`, so a changed mesh shows at the next start.
- **Item tooltip lines:** in `Register`, `registration.AddItemTooltipLines(context => lines)` adds `UiItemTooltipLine`s (a label and an
  optional value) to an item's tooltip, after the game's own rows and before the record's description. The source gets `UiItemTooltipContext`:
  the item's record string id, name, code-mod tag (`ItemInstance.ModTag`, so a mod shows what it keeps on the item: a condition, rolled
  affixes; `TagOf(modId)` a mod's own mark), quantity, level and quality. It runs on the host thread each time a tooltip is built, so it must be
  cheap and must not touch the world; it acts on the world only through `Enqueue`. The context also names the item: `Owner` (an `ItemOwner`:
  a character's inventory, a machine's or storage's site; null for a trader's stock, a crafted product's preview) and its `Index` there (-1
  without an owner; it names the item only until the inventory changes, so the mod's command checks the record and tag it expects), and
  `First`, true for the first build of the tooltip for the item as it is (another item shown before, or the item changed, its tag included),
  false while the same tooltip is built again each frame. So a mod rolls state on the first tooltip by queueing its own command when `First`
  is true and the item has no tag of its; its system tags the item (`ItemInstance.ModTag`) in a serial step. `Style` colours a line (see
  "Line style"). At most 8 lines from all sources together (the rest left out, logged once per extension); a label or value is put on one line and cut to 80
  characters, a blank value is none. A source that throws or gives a line without a label is reported once and dropped for the session.
  **Verified** by `ItemTooltipLinesTests` (order, the context, disposal, the cap and cut, a throwing and an unlabelled source dropped).
  `After` (an init property) places a line right after the game's row with that label: the row's key as the tooltip builds it, its English
  label for most rows (`Sell value`, `Value`, `Weight`; a price row's leading `-` ignored), in the game's language for the few it translates
  as it builds them; the last such row, lines placed there keep their order; no such row: the default place. Not seen in a running game.
- **Town panel lines:** in `Register`, `registration.AddTownPanelLines(context => lines)` adds lines to the HUD's town panel (the outpost the
  camera is in: name, Open to public, Research, Power, Battery charge; [town panel](game/ui-screens.md#town-panel)) under the game's own, in
  registration order (mods in load order), so several mods share it. A `UiTownLine` has a `Label` (in the labels' column, drawn as the game's
  labels), an optional `Value` (in the bars' column, centred, in the labels' look; blank is none) and `Tooltip`, and an optional `Press`: with a
  value the value is a button's caption, without one the whole line is one button captioned with the label (the game's neutral button, its
  caption in the panel's main colour). At most four lines show, of all mods together, so keep to one; the lines past them are left out, logged
  once per interface extension. The panel grows upward by one of its rows per line: its lower edge stays, and its own rows keep their distance
  from its top, so they move up with it. Return the same lines for an outpost every time, changing only their text (a line with nothing to say can
  show a dash), so the panel keeps its shape while the player looks at it. Each line is placed and sized as a copy of the Battery charge row; a
  layout the lines cannot be placed in (a UI mod's without the Power and Battery rows and bar as direct children of the panel, or with a child of
  the panel aligned other than to its top) shows none. A label or value is cut to 64 characters and put on one line (line breaks, `\n` and
  control characters become spaces), a tooltip is cut to 1,000; the panel shortens what does not fit its column, and colour tags work as in the
  game's texts. Labels, values and tooltips go through the translation catalog, as the game's own. The source runs on the host thread whenever the
  panel is arranged (each tick, each mouse move, at least 20 times a second while it shows), so it must be cheap and read only its context; a
  tick may be in flight, so it must not touch the world. It gets `UiTownContext`: `Town` (the `OutpostSnapshot`: `Number`, positive
  `PlayerTown.Number` for player outposts numbered in load order when a save loads, or negative `-(site.Index + 1)` for a level-data town where the
  player owns a house; `Name`, `Owner`, `Public`, `Power`), `Owned` (whether the player's faction owns it - true for player outposts, false for
  level-data towns where `RenameTown` and `SetTownPublic` do not apply), the `Snapshot` on screen, `Tick` read when asked, and
  `Enqueue`, to be called only from a press. A press plays the panel's click and runs only while the panel still shows the outpost it was shown
  for; it changes the world only by queueing commands, which the mod's system applies in its serial `Inputs` step, checking that the outpost still
  exists (`world.Buildings.FindTown`) and, for a change only its owner may make, that its `Owner` is still the player's faction. A source that
  throws, or returns a line without a label, is logged once and dropped for the session; a press that throws is logged. The hook keeps no state:
  nothing of it enters the state hash or a save. Without a source the panel is as before. Engine API, not in the original.
- **Character panel lines and job panel buttons:** in `Register`, `registration.AddCharacterPanelLines(context => lines)` adds lines to the
  HUD's character panel under its stats lines (`StatsText`), and `registration.AddJobPanelButtons(context => buttons)` adds buttons beside the
  jobs list (`JobsPanel`), in registration order. Both sources get `UiCharacterContext`: the `Character` the panel shows (the `CharacterSnapshot`:
  skills, XP multipliers, jobs, orders, faction; for the character panel an inspected other faction's character too, for the jobs list the
  selected one), its `Id` and `Name`, the `Snapshot` on screen, `Tick` and `Enqueue` (from a press only). A `UiCharacterLine` has a `Label` (the
  stats labels' column and look), an optional `Value` (the value column; blank is none), an optional `Bar` (0 to 1, clamped; the game's progress
  bar in the value column with the value centred on it; not finite: the source is faulty), `Tooltip` and `Press` (as a town panel line's: a
  button for the value, or one button across the line without a value; a line with a press draws no bar). Lines take the rows after the stats
  lines at their pitch and in their columns (the value from 35 % of the row, or right after a longer label; when both do not fit, the value
  stays whole and the label is cut). `StatsText` holds about six rows at 1080 lines and the game's stats take most of them: lines past its
  bottom are reached as the game's own are, by scrolling the panel (its bar shows; the arrows, track, thumb and the wheel over the panel scroll
  the stats and the mods' lines together, [Text panels](game/ui-screens.md#4-hud-mainbargui)). A layout without `StatsText` (a UI mod's) shows
  none. A `UiJobButton` is a caption, a tooltip or null, and a press. The orders panel has no free room, so when a source gives buttons the
  jobs list and its empty-list hint start one job row (int(24 × height / 1080)) lower in
  their frame and the buttons share that row above the list, side by side across its width; a layout where the list or one of its parents is
  not placed in fractions of its parent (a UI mod's) gets none, and without buttons the panel is as before. Limits, cuts and faults as the town
  panel lines: at most four lines and nine buttons of all mods together (the rest left out, logged once per extension), texts cut to 64
  characters on one line, tooltips to 1,000, translated; a source that throws or gives a line without a label (a button without a caption or
  press) is logged once and dropped for the session; a press that throws is logged. A press plays the click and runs only while the panel
  still shows the character it was shown for. Sources run on the host thread whenever the HUD is arranged (each tick, each mouse move), so they
  must be cheap and must not touch the world. A `UiJobButton` with `Lit` shows in its skin's selected state (the tab a character is on).
  `AddJobPanelButtons(source, UiJobButtonLayout)` also places the buttons: `Rows` (the default, as above, wrapping into more rows above the
  list after `PerLine` buttons) or `Columns` (left of the list, which starts that many columns further right, `PerLine` buttons a column, each
  a job row high and `ColumnWidth` job rows wide; 0.5 to 6); the first registered source that gives a layout sets it for all, and a list
  that would keep less room than it gives up shows no buttons. **Verified** by `CharacterPanelLinesTests` (order, context, disposal, caps and cuts, faulty
  sources dropped; with the installed HUD layout: placement under `StatsText`, the list lowered and restored, presses for the shown
  character). **Observed** in game (1280 x 960, Faithful UI, a new game's character and an animal of the player's, each with six stats lines and one
  mod line with a value): the line sits under the stats, the panel's bar shows and its down arrow scrolls the list; the label reads whole
  beside a short value, and a value too long to share the row with it cuts the label; at `TextScale` 0.6 the line reads whole below the HUD's
  minimum text size, and at 2 its row is twice as tall, reached by scrolling. Engine API, not in the original.
  A `UiCharacterLine` with `Divider` draws a rule across its row (one UI pixel, the stats labels' colour or `Style.Label`, half opacity;
  label may be empty, value, bar and press unused); it counts as a line. `TextScale` sizes a line's texts (label, value, a button's caption)
  against the stats lines' (1; 0.5 to 3, clamped; not finite: 1): smaller text may go below the HUD's minimum text size, to 8 pixels, and
  larger text makes the line's row as much taller (a divider's keeps the pitch). A `UiJobButton` takes `Skin` (a MyGUI skin the interface's
  resources hold, else `Kenshi_Button1Skin`), `Silent` (no click on a press; the mod posts its own sound) and `Style` (`Label` the caption's
  colour, `Icon` a marker in a square at the button's start). Not seen in a running game.
- **Character panel status:** `registration.AddCharacterStatus(context => status)` gives the character panel's status box (the bounty panel's
  `BountyText`) a `UiCharacterStatus` of two kinds. A labelled one, `new UiCharacterStatus(label, value, tooltip)`, is a status of the mod's own for a
  character the game shows no status, slave state, kidnapping or bounty for: the bounty panel shows, the label in the Title colour, the value (null or
  blank: none) in Main, the tooltip (null: none) the panel's; a game status always wins. A value only, `UiCharacterStatus.Beside(value, tooltip)` (an
  empty label), goes beside a game status that has no value of its own ("Slave", "Leader", "Kidnapped" and the like; the crime timer and the bounty amount
  keep theirs), in its value column in the Main colour. Every mod's value shows, in registration order (at most 8): the first, then the next ones
  while they share 24 characters, so keep a value short ("VOL 35"). Under the game status's tooltip come the values with a tooltip or without room on
  the row: the value as a heading, then its tooltip, a row per line, a tab between a row's label and its value, either with an optional leading
  `#rrggbb` tag. `registration.AddCharacterStatusValue(context => value)` gives
  `Beside(value)` and is asked only for a game status without a value; an `AddCharacterStatus` source is asked for any character the panel shows. Null
  is none, a value-only status with a null or blank value is none, and a label of blanks is logged once and dropped. All sources are one list in
  registration order: the first source that gives a labelled status is shown and a later one is left out and logged once; a source of the other kind
  is passed over. The source gets `UiCharacterContext` as a panel line's does. Label and value cut to 64 characters on one line; a source that throws
  is logged once and dropped. It runs whenever the HUD is arranged, so it must be cheap and must not touch the world. **Verified** by
  `StatusValueTests` (shared row in registration order, overflow into tooltip, value tooltip rows and colours, `AddCharacterStatusValue`, first
  labelled status wins, throwing source dropped once, 8-value limit, no-mod no-op). Engine API, not in the original.
- **Line style:** item tooltip lines, character panel lines and town panel lines take `Style = new UiLineStyle(Label, Value, Icon)` (an init
  property): `Label` and `Value` are text colours (RGB 0 to 1, alpha not used; not finite: none; clamped) over the panel's own (a button's
  caption takes the colour of the text it shows), and `Icon` an image file path (as a `UiNode`'s `Image`, e.g.
  `Path.Combine(context.Folder, "rank.png")`) drawn in a square of the row's height before the label, which moves right. Tooltips draw no
  icon. Engine API, not in the original.
- **Dialogue replies:** in `Register`, `registration.AddDialogueReplies(context => replies)` adds player replies to the open conversation,
  after the game's own choices, numbered on with them (the number keys pick them too). `UiDialogueContext` gives the `Conversation`
  (`ConversationView`: NPC, player and speaker ids, the line, the game's choices, the log, `PlayerStarted`: opened by a player character's talk
  order, false for an NPC's approach or any other event), the `Npc`, `Player` and `Speaker` snapshots (record
  id, faction, name; null when not in the snapshot), the `Snapshot`, `Tick`, `Enqueue` and `Leave()` (queues `EndConversation`). Answer the
  `UiDialogueReply`s (text, press) to offer for that line, or none; the source is asked again only when the NPC, the line or the choices
  change, so it must not decide by time. A chosen reply runs its press on the host thread (it may open the mod's own window, queue commands
  or `Leave()`); the conversation goes on unless the press ends it. At most four replies of all mods together (the rest left out, logged once per extension); a text is put on one line and
  cut to 200 characters. A source that throws or gives a reply without a text or press is logged once and dropped; a press that throws is
  logged. Without a source the conversation window is as before. Engine API, not in the original.
- **Settings:** `AddSettings(object)`, once per mod: the object's public get/set properties marked
  `[Setting(label, Hint, Min, Max, Step, Options, MaxLength, Secret, SubGroup, VisibleWhen, Look, Tab, Header, Server)]` (`ModSettings.cs`) become one group, in declaration order (a
  sub-group's settings together at its first one's place), under the mod's row on the Settings screen's Mods page
  ([native UI](native-ui.md#settings)): `bool` an Off | On switch, `int`/`float`/`double` a slider (Min and Max required; Step 0 = 1 for `int`, a
  hundredth of the range otherwise), an enum or a `string` with Options a list, a `string` without Options a free text box (one line, at most
  `MaxLength` characters, 0 meaning 256, up to 4096; a click types in it, Enter, Tab or a click elsewhere keeps the text, Esc drops it; control
  characters become spaces, a longer text is cut, and a saved value that is too long or holds a control character is ignored; a text longer than
  the box is cut at its edge and slides with the caret while typed; `Secret`, for a key or a password, shows a star per character, also while
  typed, and is not copied to the clipboard, but is kept as plain text like the other values). `SubGroup` puts a setting under a sub-group header of that name (its
  own fold, at its first setting's place); `VisibleWhen` names a public `bool` property of the same object and hides the setting while it is false,
  so a switch can hide its dependents (the page reads it every frame; a throw from it is logged and the setting stays shown). Both are optional; a
  `VisibleWhen` that is not such a property refuses the mod; `Secret` on anything but a free text refuses it too. A game older than
  `SubGroup`, `VisibleWhen` or `Secret` fails reading the attribute, so a mod using them sets `gameVersion`. Another type, a number without a range, a list whose value is not one of its options, a
  struct (the page would change a copy) or no marked property refuses the mod. The player's values are kept in `meitou.user.json` (`modSettings`: mod
  id, key, invariant text; a default is not kept) and set on the object before `AddSettings` returns, a number clamped to its range, a value that is
  not one of the setting's (or not finite) ignored with a log line; the values the object had are the defaults Reset and Restore defaults put back as
  they were, not snapped to the step (Restore defaults also drops every kept mod value). The page sets a changed property at once on the interface's
  thread, outside the tick, and raises the returned group's `Changed`; a throw from the setter or a handler is logged and shown as the page's
  notice. A value the mod sets itself with `ModSetting.Set` or `Reset` (a window's place, an in-game slider) raises `Changed` the same way and is
  kept in `meitou.user.json` like the page's, the file written 2 s after the last change of a mod's setting or preset
  (`GameMods.WriteModSettings`) and when the game closes; call them on the interface's thread. A slider's arrow keys move one Step. A property of type `Action`
  (a public get is enough) is a button row: its caption the attribute's `Button` (else the label), a click (or `ModSetting.Press()`) runs the
  delegate on the interface's thread, a throw logged and shown as the page's notice; it keeps no value and Reset passes it by. Named presets
  (`ModSettingsGroup`): `SavePreset(name)` keeps every value setting's value under a name (1 to 64 characters on one line, at most 64 presets;
  the same name replaces), `ApplyPreset(name)` sets the values back as `Set` does (raising `Changed`; a value no longer valid is skipped),
  `DeletePreset(name)`, `Presets` (names, in the order first saved) and `PresetsChanged`; kept in `meitou.user.json` (`modSettingPresets`: mod
  id, preset, key, text), not dropped by Restore defaults, and read once the game starts the mods (after `Initialize`). With buttons and a text
  setting for the name a mod builds its own preset slots. A mod copies what its simulation needs in a serial step (its system's `Inputs`). **Verified** by
  `ModdingTests`; the page **Observed** drawn (2026-11-04, Windows, Vulkan, `--settings-showcase` changed locally to open it with a scratch group).
- **Server-wide settings:** `[Setting(..., Server = true)]`, or `ModSettingsGroup.MakeServerWide(keys)` on the group `AddSettings` returned (for
  a mod that also runs on games without it: an older game fails reading the attribute, so call the method by reflection), makes a setting the
  server's for everyone who plays on it. A button or a `Secret` cannot be server-wide (refused). The server sends its values with its world
  settings ([replication](replication.md#world-settings)); while a client plays there, the property holds the server's value (`ModSetting.Ruled`)
  and the player's own stays in `meitou.user.json`, coming back when the game leaves the server. The Mods page shows the row greyed and tagged
  "Overridden by host", except to the server's host and admins, whose change is sent to the server while it runs and set there as the page
  sets it (raising `Changed` on the server and then on each client). A server-only plugin's settings exist only on the server, so no client shows
  them. In a game of one's own the setting is an ordinary one. Engine API, not in the original. **Verified** by `ServerWideSettingsTests`.
- **Lua settings:** a KenshiLua mod (`scripts/init/*.lua`, `Meitou.Lua`) has `settings.get(key, default)`, `settings.set(key, value)` and
  `settings.register(schema)`, scoped to the mod (`LuaSettingsStore`). A key is 1 to 64 letters, digits, `_ - .`; a value a boolean, a finite
  number or a string of at most 256 characters; at most 64 values a mod. They are kept in `meitou.user.json` (`modSettings` under `lua:` and
  the mod's name, typed text: `b:`, `n:`, `s:`) and written as a code mod's are. `register` takes a list of `{ key, label, hint, type, default,
  min, max, step, options }` (`type`: `boolean`, `number` with `min` below `max`, `string`, or `choice` with 1 to 32 `options`; at most 64) and
  shows them as the mod's group on the Mods page, after the code mods' (`ModSetting` with a getter and setter in place of a property: no
  `VisibleWhen`, `SubGroup`, `Tab`, `Look` or `Secret`); a declared key is set as its row sets it (a number clamped and snapped). It answers `true` or
  `false` and why; a second call (a hot reload) replaces the group, keeping the values. `get` of a declared key gives its value; of another, the
  kept value or `default`. Also `camera.worldToScreen(x, y, z)` (viewport pixels and whether the point is on screen; nil without a camera or
  behind it) and `input.isKeyDown(name)` (a `Key` name such as `LeftShift`, held at the host's last frame, read-only; false for another name or
  while a text box or the console has the keyboard). None of them touches the simulation. The scripts run in the world's tick
  ([Lua in the tick](simulation.md#lua-in-the-tick)): the store keeps the values under a lock and copies changes into the config on the
  interface's thread each frame and before the settings are saved. Engine API, not in KenshiLua.
- **Lua compatibility** (**Observed** in KenshiLua's
  [MyGUI reference](https://github.com/Genpretz/KenshiLua/blob/e0833fc31c17d34a25fbe463e0fa0df41e264da7/docs/MyGUIReference.md)
  and `ActivePlatoonBinding`). The widget methods `setPosition`, `setSize` and `setCoord` take `MyGUI.IntPoint`, `MyGUI.IntSize` and
  `MyGUI.IntCoord` respectively or separate numbers. Meitou reads `getPlatoon():getSquadSize()` from the whole squad roster,
  including members outside the Lua scan and births earlier in the callback. `MyGUI.Gui` finds named widgets in the mod's sandbox.
  `MyGUI.InputManager` tracks that sandbox's key focus and reads pointer position and held modifiers from the host. `findWidget` and
  `resetKeyFocus` also work through the legacy MyGUI helpers. A mod's own `mygui.ui` module takes precedence over the built-in shim.
- **Observed** in [KenshiLua's bindings](https://github.com/Genpretz/KenshiLua/tree/e0833fc31c17d34a25fbe463e0fa0df41e264da7/src/Bindings/Kenshi)
  (`Character`, `MedicalSystem`, `UseableStuff`, `StdSet`, `RootObjectFactory`). `isSlave()` gives a number, `isChained` a boolean field,
  `isKidnapped()` and `isPrisonerFreeToGo()` booleans. Meitou reads `inWhat:getBuilding():getUseableStuff().currentOperators` as a set
  of character handles from live fixture occupants or arrived furniture users. `pairs` yields handle and true. `size`, `has` and `toTable`
  query that snapshot. See [script commands](simulation.md#script-commands) for `setName`, `medical:knockoutForceTimer`,
  `medical.knockoutTimer` and `createRandomCharacter(faction, position, platoon, template, home, age)`.
- **Observed** in Kenshi 1.0.68. `MedicalSystem::knockoutForceTimer` (0x1405c75d0) only stores the argument at +0xa0.
  `RootObjectFactory::createRandomCharacter` (0x1405836e0) defaults a missing template to CHARACTER `random character base` for the player,
  `random character base-copy` otherwise. The age (KenshiLua default 0) reaches the animal constructor unchanged through 0x140583400 and
  0x140581770, stored at +0x6fc and +0x700 by 0x1405c8150. Without a platoon, `Faction::choosePlatoon` (0x1406b9c60) takes the player's
  current platoon unless full or an NPC faction's last platoon, creating a blank one when needed. A home goes to `getOwnerships` (0x1407956a0),
  shared by the player's faction or the NPC platoon, through `setHomeBuilding` and `addOwnedObject`.
- **Lua save data:** what a KenshiLua mod writes in its `onPlayerSerialise` (`PlayerInterface::serialise`) handler comes back in
  `onPlayerLoadFromSerialise` (`PlayerInterface::loadFromSerialise`) when that save is loaded: when each runs and what the GameData holds is in
  [Lua save data](simulation.md#lua-save-data). `settings` above is for the whole installation, not per save.
- **Lua globals and order** (**Observed** in KenshiLua's
  [script loader](https://github.com/Genpretz/KenshiLua/blob/e0833fc31c17d34a25fbe463e0fa0df41e264da7/src/ScriptLoader.cpp)). Mods start,
  and get every event, in load order; a hot reload keeps the mod's place. They share one script (`LuaRuntime`). A plain `Name = value` stays the
  mod's own; `_G.Name = value` (or `rawset(_G, ...)`) is seen by every mod, by plain name too unless it has its own global of that name. The
  last writer wins, and later changes are seen. A shared function runs with its own mod's globals and API, but its instructions, world actions
  and errors count for the mod that calls it. What a mod shared outlives its stop. Meitou only: a mod's init files share their plain globals
  (KenshiLua gives each file its own); the libraries and the API are each mod's own copy, read through `_G` but absent from `pairs(_G)` and
  `rawget(_G, ...)`, so setting `_G.print` does not change another mod's `print`. The `string` table is one for all mods.
- **Lua bare locals:** MoonSharp 3.0.0-beta.1 (moonsharp-devs/moonsharp#263) starts a bare `local x` inside a generic `for ... in` loop with the
  loop's hidden iterator values, not `nil`. Every Lua chunk the host loads (scripts, `require`d modules, the `meitou.ui` prelude) goes through
  `LuaLocalInitializer` first, which gives each bare `local` outside strings and comments an explicit `= nil`: line numbers stay, error columns
  on such a line shift. **Verified** by `KenshiLuaTests.BareLocalInGenericForLoop_StartsAsNil_AndPreservesStringsAndComments`.
- **Feature rows:** `Header = true` on a `bool` or a list with a `SubGroup` makes it that sub-group's header row
  (`ModSettingsRows.AddModSubGroup`): its label, hint and control on the header's line and the sub-group's other settings folded under it,
  as a feature's switch on the game's own pages; no arrow while nothing under it is visible (a `VisibleWhen` on the others hides them while
  the switch is off). One per sub-group; a second one, one without a `SubGroup` or one of another kind refuses the mod.
- **Graphics tabs:** `Tab = GraphicsTab.PostFx` (or `Lighting`, `Water`, `Terrain`, `Vegetation`, `Objects`, `Characters`, `Sky`, `Colour`,
  `Interface`) on a `[Setting]` shows it on that tab of the Graphics page as well ([native UI](native-ui.md#settings),
  `ModSettingsRows.TabRows`): after the game's own rows, mod after mod in load order, a setting without a `SubGroup` as a row of the tab and
  the others under their sub-group's header, each top row with the mod's name on a plate (cut past 16 characters). `[SettingsTab(tab)]` on
  the object's class is the tab of every setting that names none. The row stays on the Mods page too and both edit the one property. On a
  tab, under a preset, a `Look` setting is marked when it differs from the preset's value and its Reset goes back to it (elsewhere: the
  default). The search lists a mod's settings under Mods only, and the launcher shows none. A game older than `Tab` fails reading the
  attribute, so a mod using it sets `gameVersion`. **Observed** (2026-11-27, Windows, a scratch mod registering PZA's Post-FX settings
  class with `[SettingsTab(GraphicsTab.PostFx)]`): its 12 lists and 2 switches came after Heat haze on Post FX with the mod's
  name beside each, and an effect turned on showed its sub-group's fold under it.
- **Look presets:** `Look = true` on a `[Setting]` makes it part of the look ([native UI](native-ui.md#settings), `LookModSettings`): the
  Graphics page's look presets hold its value (`mods` in the preset file and its share code: mod id, setting key, the saved text; only values
  that are not the default), set it when a preset is chosen (through `ModSetting`'s own set, raising `Changed`; back to the default for a
  preset that holds none, as Meitou; a held value that is no longer one of the setting's falls back to the default too), and count it among the
  "unsaved changes" when it differs. A preset keeps the values of a mod that is not running when it is saved again. Plain Faithful leaves the
  mods' settings alone; a Faithful preset sets them as a Meitou one does. A mod ships presets as files: `presets/*.json` in its folder (any enabled mod, with code or without; the look preset
  format: `format`, `name`, `meitou`, optional `look` (`faithful`: a Faithful preset, its values over the game's), `values` by the keys
  `meitou.user.json`'s `graphics` uses, optional `mods`), listed in the look
  drop-down after the player's with the mod's name, in load order; a name a look already has is left out, and the player cannot save over
  one (Save as makes a copy). A game older than `Look` fails reading the attribute, so a mod using it sets `gameVersion`; an older game or
  launcher ignores `mods` in a preset. The launcher lists the mods' presets too and writes a chosen preset's `mods` values
  ([launcher](launcher.md)). **Verified** by `LookModSettingsTests` (capture, apply, count; the file and code round trip, a save without mod values keeping the file's). **Observed** (2026-11-27: the look drop-down drawn
  with a scratch mod's preset, `--settings-showcase`; with the mods' settings given to that menu for the run, choosing the mod's preset set its
  look setting and the picture took the mod's tint, and Meitou or another preset put it back; a setting the mod changed itself was in
  `meitou.user.json` 2 s later, the game still running).
- **Translations:** `context.Language` is the game's locale code (`en_GB` for English, `ru_RU`, `zh_CN`, a translation mod's own; fixed for
  the process). `context.AddTranslations(domain, folder = null)` (in `Initialize`) reads the gettext catalogue
  `<folder>/locale/<language>/LC_MESSAGES/<domain>.mo` (else `.po`) of that language: the folder named by the code ignoring case, else the first
  of the same language part (`de` of `de_DE`); English reads `en_GB` when there is one. `folder` is the mod's own when null, a relative path is
  under it, and a full path may name another, such as an installed original's mod folder ([catalogue layout](formats/localisation.md#code-mods-catalogues)).
  False when there is none or it cannot be read (logged). `context.AddTranslations(language, messages, context = null)` adds translations given
  directly (English text to translation pairs, such as texts read at runtime from an original's DLL, under one `msgctxt` when given; an empty
  translation is left out) as such a catalogue, kept only when `language` is the game's (the same code ignoring case, else the same part before
  `_`; false otherwise; **Observed**, 2026-11-24 scratch check of `ModTranslations`). Catalogues are looked up by the English text in the
  order added. Then the mod's
  `UiNode` texts (not a text box's), right-click menu rows, squad AI options and building panel buttons (captions and tooltips), its settings'
  labels, hints, sub-groups, buttons and choices (a choice is still saved by its own text), its key actions' labels and its job types'
  names in the jobs panel show through them, the
  game's own lookup after as before; other texts the mod passes through `context.Tr(english)` (the mod's catalogues, then the game's and
  Meitou's, else unchanged; any thread), `Tr(english, args)` (`{1}` placeholders, as `Loc.Tr`), `TrIn(context, english)` (`msgctxt`) and
  `Plural(singular, plural, n, args)` (the catalogue's `Plural-Forms`). Without catalogues every text shows as written. Engine API, not in the
  original.
- **Weather kinds:** a WEATHER or EFFECT `affect type` outside 1-5 is kept as its number, with ARMOUR `weather protection<N>` and RACE `weather
  immunity<N>` naming it the same way, so a mod defines a hazard in data and acts on it from its own system
  ([weather](formats/weather.md#effects-on-characters), "Undefined kinds": what the vanilla systems still do with such a kind). Nothing
  claims a number; take one from 1000 up, as the other mod codes.
- **Ammunition** (data; engine extension, not in the original): one kind per gun needs nothing new: a CROSSBOW loads the ITEM its `ammo` names (only
  the first entry is read), so a mod's gun naming its own cartridge loads only that and no base crossbow loads it. CROSSBOW reference list `meitou
  ammo` adds more kinds after `ammo`, in the order the gun prefers them (with `ammo` empty, the list alone; a crossbow with neither has infinite
  ammunition); an entry that is missing (a dependency mod not enabled) or not an ITEM record is left out with a warning in the log, and a crossbow
  with no `ammo` whose list leaves nothing loads nothing (with a warning), never turning infinite. A reload loads the first kind the shooter carries
  (its sections, then its backpack; the list's order wins) and takes its bolt; the `num shots` it loads keep that kind until spent, also through a
  swap to another crossbow. ITEM floats `meitou damage mult` and `meitou bleed mult` (default 1, 0 to 100), `meitou range mult` (default 1, 0.1 to
  10), `meitou speed mult` (default 1, 0.1 to 10) and the file `meitou live ammo` change a bolt of that item, with any crossbow whose list holds it
  (its `ammo` included): its pierce damage; the crossbow's range and shot speed times the kind's, for the bolt's flight and for the shooter's range
  test, line of fire and aim lead; the bleed multiplier of its hit (the original's 2 times it), before code mods' hit filters; and its mesh in
  flight and stuck in a body or the ground (the bolts drawn loaded on the crossbow keep its own `live ammo`). A value that is not finite reads 1 and
  one outside its bounds the nearest bound, each with a warning in the log. The tooltip's "Ammunition type:" names every kind; it and the
  ammunition's tooltip show neither the kinds' numbers nor which kind is loaded, and the player cannot choose one but by what it carries. An NPC
  made with such a crossbow gets one stack of `ammo` (else the list's first ITEM) unless it holds a kind of the list. Turrets are not affected.
  Loaded bolts are not saved, as before. Without these fields the ranged fight, its state hash and NPC kits are as before. The construction set does
  not offer the fields (its `fcs.def` declares none of them): write the records with `FcsWriter` (`src/Meitou.Data/Fcs`). A gun should still name
  its first kind in `ammo`, the field the original game reads.
- **Stat modifiers:** `cold.Stats.Modifiers.Set(key, stat, amount)` / `Remove(key, stat)` / `RemoveAll(key)` (`StatModifiers`) add a temporary
  amount to a character's stat (a drug's +10 strength, a sickness's -5 dexterity) under the mod's own key. Every gameplay read of the stat
  (`CharacterStats` indexer, `Strength`...) adds it before the injury, hunger, gear and animal-age multipliers, and the stats window shows it;
  training (`Gain`, the XP difference terms), saves, the debug stat boost, taming and the debug editor use `Stored(stat)`, so it is never trained in or
  saved. It enters the state hash once one is set, and is not persisted: keep it in the mod's `IModSaveData` and set it again after a load.
  Medic, HiveMedic and Vet share one storage. Change it from the mod's system outside the parallel phases. The body's look reads the stored value;
  a new body (a race change at character creation) starts without modifiers. **Verified** by `StatsTests` (reads, save, gain, hash). The
  [modifier table](#registration-surface) covers the same and more (`world.Modifiers.ForCharacter(id).Set(key, ModifierTarget.Of(stat),
  ModifierOp.Add, amount)`, or any other operation, for a race or race group too); both count, these amounts among the table's adds.
- **Carry capacity:** `cold.Stats.CarryModifiers.Set(key, term, amount)` / `Remove(key, term)` / `RemoveAll(key)` (`CarryModifiers`,
  `src/Meitou.Simulation/Bodies`) change a character's carrying capacity under keys of the mod's own, for race traits and gear (a frame pack's +20 kg)
  without touching strength, which also drives damage, blood and training. `CarryTerm.Scale` amounts add a fraction of the game's capacity
  (0.25: a quarter more), `CarryTerm.Kilograms` amounts add kilograms; the capacity becomes the game's own times (1 + the scales) plus the
  kilograms, never below 0 (each sum is held within plus or minus 1,000,000 kg and 1,000 times). A capacity of 0 (scales adding up to -1 or
  less) leaves a character carrying anything unable to move. The game's own is `carry weight mult` x strength x its injury multiplier +
  `encumbrance base` ([stats](game/character-stats.md), "Encumbrance and carrying"), so the modifiers act after strength and its injuries. Every
  reader takes them: the encumbrance factor (run speed, hunger, the strength and athletics training it drives, combat), the inventory window's
  maximum and burden word, and the "Max carry weight" lines of the HUD and the stats window. The window's maximum has no `carry weight mult`
  (as in the game), so a scale adds fewer kilograms there than it gives the factor. Keys are shared by every mod: prefix yours with your mod id
  (`context.Id + ".pack"`), and amounts of different keys add up. It enters the state hash once one is set, and is not saved: keep it in the
  mod's `IModSaveData` (or work it out again from worn gear) and set it again after a load, for example in `IWorldReady`. Change it, and even
  read `CarryModifiers` (it is made on first use), only from the mod's system outside the parallel phases. A new body starts without modifiers.
  The [modifier table](#registration-surface)'s carrying capacity (`ModifierTarget.Of(BodyNumber.Carry)`, `Scale` and `Add`) covers the same
  and more, for a race or race group too; both count. Engine API, not in the original.
- **Speed caps:** `cold.SpeedCaps.Set(key, speed)` / `Remove(key)` (`SpeedCaps`, `src/Meitou.Simulation/Movement`) hold a character's walking
  speed at most `speed` units per second under a key of the mod's own (`context.Id + ".pace"`); the lowest cap of all keys counts (`Lowest`).
  It holds every walk out of combat after the game's own speed chain: a path walk (a move order's run under threat and its group speed
  included) and a follower's last steps to its aim; a fight's steps are the combat system's and are not held. Engine API, not in the original.
  It enters the state hash while any cap is set and is not saved: keep it in the mod's `IModSaveData` and set it again after a load (for
  example in `IWorldReady`). Change it only from the mod's system outside the parallel phases. **Verified** by `SpeedCapsTests`.
- **Job checks:** `world.Decisions.JobCheck(world, slot, k)` answers whether job `k` of a character's list would run now, as the job pass
  asks it (the jobs switch, the repertoire, the list tests, the type's contributors in order and the desire filters): `Can` when it would start
  or runs (`Running`), else `Why`. A Medic, Splint Rigging or Robotics job answers by its finder (a patient that needs this medic's kits), a
  Find and rescue job by the rescue finder (a downed ally to carry to a free bed). It calls the contributors' `IJobSource.CanRun`, which must stay
  a read; serial phases only. It starts nothing and records nothing. Engine API, not in the original. **Verified** by `FirstAidTests`.
- **Modifiers:** `world.Modifiers` (`ModifierTable`, `src/Meitou.Simulation/Bodies`) holds keyed modifiers for every character of a race group
  (`ForRaceGroup(groupId)`, the RACE_GROUP's string id, not its name: the editor's race, with every RACE it lists, those a mod adds included; Human's
  is `42900-rebirth.mod`), of a race (`ForRace(raceId)`, the RACE string id: the editor's subrace), each reaching characters made later too, or for
  one character (`ForCharacter(id)`, kept with its body). A RACE listed by several groups belongs to the last, as in the game (`RaceData.GroupId`).
  Each is a `ModifierSet`: `Set(key, target, op, amount, priority)` / `Remove(key, target, op)` / `RemoveAll(key)`, keys shared by every mod (prefix
  yours with your mod id). A target is a stat (`ModifierTarget.Of(StatsEnumerated)`, a code mod's skill by `Of(ModSkill)`), a body number
  (`Of(BodyNumber)`: carrying capacity, heal, bleed and hunger rates, blood capacity, run, walk and swim speed, vision range, speed in combat, extra
  attack slots, damage taken, slave price) or a race trait: a switch (`Of(RaceSwitch)`: robot, swims, carriable, enters buildings, self healing, no
  hats, no shirts, no shoes), an immunity to a kind of weather (`ImmuneTo(kind)`) or a special food (`Eats(itemId)`). Numbers combine whatever the
  order mods set them: `Set` (`ModifierOp.Set`) puts a value in place of the game's own, the one of highest priority winning (ties: the greater key,
  ordinal, and for one key in several scopes the most specific); then the value x (1 + the summed `Scale`s) x the product of the `Multiply`s + the
  summed `Add`s, held at least the highest `Floor` and at most the lowest `Cap` (the cap wins over a floor above it). Scales are summed within plus or
  minus 1,000, multiplies within plus or minus 1,000,000 and adds within plus or minus 1,000,000. Traits take `Set` only (`SetTrait(key, trait, on,
  priority)`): the winner turns the race's own value on or off, so a mod can also take an immunity or a special food away. Group, race and character
  modifiers on one target combine as one list, in that order. Vet and HiveMedic are Medic's stat; Weapons and Survival, which have no value of their
  own, are refused. A stat's modifiers act where `Stats.Modifiers`' amounts do (before the injury, hunger, gear and animal-age multipliers, never
  trained in or saved), with those amounts counted among the table's adds; carrying capacity's act on the game's capacity with `CarryModifiers` folded
  in (its scales with the table's, its kilograms with the adds), never below 0; damage taken multiplies a blow's damage after armour and toughness and
  the harm of acid, fire and gas (dust and rain only blind), never below 0; the race's numbers and traits are read through a copy of the race with
  them applied (`cold.Race`, so every system that reads the race takes them; the race as loaded stays the game's: `ForRace` and `ForRaceGroup` match
  it, not the copy). Blood capacity changes minimum and maximum blood together and run speed both ends of the running range, each through the same
  terms; extra attack slots round down. A saved platoon's member healing before it is made takes its race's modifiers. Cost: one null check per reader
  (stat reads, carrying, damage, weather) until a mod sets a modifier; after that, one compare per character each tick after the inputs (new
  characters, a changed race and characters back on the map pick theirs up there), and a change to a set works out the terms of the characters it
  reaches at once, so change modifiers on events, not every tick. Get and change sets only from serial phases (a system's serial step or inputs,
  `IWorldReady`): `ForRaceGroup`, `ForRace` and `ForCharacter` make a set on first use. What they give (stats, the race, carrying, damage) is read
  from any phase. They enter the state hash once a modifier is set, and are not saved: keep them in the mod's `IModSaveData` and set them again after
  a load, for example in `IWorldReady`. A new body (a race change at character creation) starts without its character modifiers. Engine API, not in
  the original.
- **Sounds:** `world.PostSound(eventName, characterId)` plays a named sound event on a character, `world.PostSound(eventName, point)` at a world
  point and `world.PostInterfaceSound(eventName)` on the interface (heard alike wherever the camera is), each with an optional switch
  (`switchGroup`, `switchValue`); `ModContext` has the same three calls for code off the tick (an interface press), sent to the running world.
  The event is any the loaded banks hold, by name: the game's ([audio](audio.md): `Impact`, `Character_Lock`, `Notifications`...) or a mod
  bank's loaded through `RE_Kenshi.json` `SoundBanks` ([mod sound banks](audio.md#mod-sound-banks)). Display only: the call queues the event
  for the host as the game's own sounds are queued (nothing without audio, as headless), the simulation never reads it and it is not hashed,
  so a system may call it in any phase and from any thread. The host plays it in the frame, never setting a switch on an object of the game's,
  so the game's own voices, footsteps and impacts keep their switches: a character event without a switch goes on the character's own sound
  object and follows it; one with a switch goes on one of eight pooled objects of the mods' own, placed where the character is; a point event
  goes on one of those placed at the point; an interface event on an unplaced object of the mods' own. A character event plays only while the
  character is near enough to have a sound object (`CharacterSounds.TrackRadius`) and within 1000 units of the camera, a point event within
  the same 1000 units. The pooled objects are shared by every mod and reused round robin, and a switch stays on an object until changed, so
  set the switch on every post that needs one. Each call has an overload with `out SoundHandle handle` after its required arguments
  (`PostSound(eventName, characterId, out handle, switchGroup, switchValue)`, `PostSound(sound, anchor, out handle, volume)`, ...; on
  `World` and `ModContext`): `handle.Stop(fadeSeconds = 0)` (0 to 10; any thread) ends that playback alone, a loop too, its sounds tagged
  as Wwise's playing ids are (`WwisePlayer.NewPlaying` / `StopPlaying`), fading over the seconds; stopped before the host plays it, it never
  starts; again, or once it ended, it does nothing. `Queued` is false when nothing was queued (no world, no audio, a rejected request:
  `SoundHandle.None`), `Stopped` once stopped. A loop on a pooled object can still be moved by a later post; one on the character's own
  object follows it. An unknown name plays nothing (the player gives up on it after ten seconds). Several mods post freely. An empty name or
  a point that is not finite throws, also before the first world; an empty character id plays nothing. Engine API, not in the original.
  On `ModContext` a name ending in `.wav` is a loose file under the mod's folder (a relative path; one outside it or missing plays nothing,
  logged once), a 16-bit PCM WAV of at most 20 s, read once by the host: it plays as one Wwise sound made for it, on the mods' interface
  object or on a pooled object at the point or the character's place (it does not follow), through the SFX bus `59927CD0` when placed (the
  SFX slider and the pause ducking take it) with Meitou's attenuation (linear from full at the object to silence at 1000 units), on the
  master bus on the interface (no slider). `PostSound(sound, EffectAnchor at, volume = 1)` plays an event or loose file on an anchor: a
  point there, a bone or weapon on its character, a building or bolt where it is drawn now (host thread only); `volume` (0 to 4) scales a
  loose file, a bank event keeps its level; false when nothing was queued (true with no world or audio). **Observed** by a scratch program mixing
  a synthetic WAV offline (heard at the listener, distance attenuation, volume), not heard in the game; the handle's stop (one playback ended
  among others on the object, a stop before the host plays it, the fade) **Observed** by a scratch program against `WwisePlayer` with a loose
  WAV.
- <a id="shot-sounds"></a>**Shot sounds:** what a ranged shot sounds like is set by data, by code, or both. Data: a CROSSBOW or GUN_DATA
  record's `meitou shoot sound` (Meitou only, trimmed) names the sound its shots play instead of the game's `Attack`: a bank event by name, posted
  with no switch set, or a 16-bit PCM `.wav` of at most 20 s named as the record's other file paths are (from the install, `.\mods\<mod>\...` or a
  Workshop folder), read at load. A file that is not there or cannot be read is logged at load (`warning ... meitou shoot sound`) and the
  weapon keeps the game's sound. Code: `AddShotSound(Func<ShotSound, ShotSoundChoice, ShotSoundChoice> choose, params string[] sounds)` on
  `ModContext` is asked on the host thread
  about every shot heard within 1000 units of the camera: a character's crossbow (`ShotSoundSource.Crossbow`, every CROSSBOW record: bows, guns,
  harpoon guns), a turret's gun (`Turret`) and a mod's bolt fired with a `ShootSound` (`ModBolt`). `ShotSound` gives the shooter (a turret's
  gunner), the record's string id (`Weapon`, null for a mod's bolt), where it sounds (`At`: the shooter's place or the muzzle), the sound the
  game plays (`Sound`: the record's `meitou shoot sound`, else `Attack`) and, for the game's turret `Attack`, its `Weapons` switch value
  (`WeaponsSwitch`, from the gun's `shoot sound`: `Crossbow`, `Harpoon`, `Crossbow_Turret`, `Harpoon_Turret`). Every mod's filter is asked in
  load order, each handed the answer before it, starting from `ShotSoundChoice.Keep`; it returns that answer (a filter with nothing to say
  about a shot returns it, since `Keep` would undo the mods' before it), `Keep` (the game's sound), `Silence` (nothing: a mod that layers or
  varies its own sound with `PostSound`) or `Play(sound, volume = 1)`: a bank event, or a `.wav` under the folder of the mod that chose it (a
  relative path, as `PostSound` takes them), `volume` (0 to 4) scaling a `.wav`. A later filter sees an earlier one's `Play` with the sound name
  as that mod gave it; answering `Play` with that same name (at another volume, say) plays the earlier mod's file, and with `ShotSound.Sound`
  the record's own. A filter that throws or answers an empty sound, a volume outside 0 to 4, or a `.wav` not under its folder or not a 16-bit
  PCM WAV of at most 20 s is turned off for the session (logged once, with the player's notice for a mod built for another version). Where
  it plays: a bank event of a crossbow on the shooter's own sound object (it follows the shooter, as the game's `Attack`), of a turret or bolt on
  one of the mods' pooled objects at the muzzle; a `.wav` on a pooled object at the shooter's place or the muzzle (it does not follow), through
  the SFX bus as `PostSound`'s (the shot plays through the same placement as a posted sound). `sounds` names the `.wav` files a filter may
  play, read at load; one it does not name is read the first time it plays, on the host thread, as `PostSound` reads one. Display only:
  the simulation never reads it and it is not hashed; a multiplayer client knows the weapon record too (the crossbow the character is seen with), so each client
  hears what its own data and mods choose. With no record naming a sound and no filter, every shot plays as before. To enter the field in
  the construction set, add `meitou shoot sound: "" "Meitou: this weapon's own shot sound"` under `[CROSSBOW]` and `[GUN_DATA]` in the
  install's `fcs.def` (kept as the weapon fields above are). Engine API, not in the original.
- **Status effects:** `AddStatusEffect(new StatusEffect(id, name) { Description, Tone, Stacking, MaxStacks, Modifiers, Terms, Tags, Priority })`
  ([across mods](modding-status-effects.md): tags, priority and the rules that keep many mods' effects compatible) (`StatusEffects`,
  `src/Meitou.Simulation/Bodies`) adds a named effect (a poison, a drug, a blessing) the mod's systems put on a character with `effect.Apply(world,
  character, hours, stacks)` (positive infinity: until removed) and take off with `Remove(world, character)`; `On(world, character)` or `On(stats)`
  reads it (ticks left, -1 forever, and stacks) and `stats.EffectsOrNull` lists every effect a character holds. Applying it again follows
  `Stacking`: `Refresh` starts the time again, `Extend` adds the hours, `Stack` adds stacks up to `MaxStacks` and starts the time again (a stack
  count read from a save is held to the same rule). While it lasts its `Modifiers` (stat, amount per stack; the list is copied at registration) are
  set through the character's [stat modifiers](#registration-surface) under the key `effect:<id>`, so they work and display as any modifier (a mod's
  own modifier key must not start with `effect:`). Its `Terms` (`StatusEffectTerm`: a [modifier](#registration-surface) target, operation,
  amount and priority, copied at registration) go on the character's `world.Modifiers.ForCharacter` set under the same key, so an effect changes
  anything the modifier table does (run speed, damage taken, a weather immunity, a race switch); per stack an `Add` or `Scale` amount counts
  once more and a `Multiply` applies once more, while `Set`, `Cap`, `Floor` and traits stay as given. It ends by itself on the tick its time runs
  out, counted in ticks of game time after the slow world, only while its character is in the world (an NPC whose platoon is off screen keeps its
  time; a corpse's counts on). The HUD's State line shows the effects of a selected or inspected character: where it would read Normal, the first
  effect's name (highest `Priority` first, then registration order) in its tone's colour, with "+N" for N more; its tooltip lists every effect with its stacks, game time
  left and description, after the line's own text. Any other state (dead, caged, unconscious, sleeping, aiming or reloading, defensive, a weather
  notice) keeps its word, so the effects are then in the tooltip only, and in a cage without a lock, which has no State line, nowhere. Saved with
  the character in its STATS record ([save](formats/save.md#compatibility-exceptions)), so it follows the character through squad moves and
  recruiting, and set again with its amounts at a load and its terms when the world starts, before `IWorldReady` (a character read from a save
  later, on the effects' next step). An effect of a mod not running now is kept and saved again, not shown, adding nothing, its time standing
  still; `StatusEffects.Forget(stats, id)` drops any id, registered or not (an effect a mod renamed, or one of a mod that is gone). Effects enter
  the state hash while a character holds one. Apply, Remove and Forget run from the mod's system outside the parallel phases, as stat modifiers.
  `Forget` drops any mod's effect, by design (it is the cure for orphans), so a mod forgets only ids it knows to be its own or orphaned. Refused:
  a bad id (1 to 48 letters, digits, `_`, `.`, `-`), a tag that is not 1 to 32 lower-case letters, digits, `_`, `.`, `-` or is given twice, an id another effect has (case-insensitive), a blank name or one over 32 characters,
  `MaxStacks` below 1, an unknown tone or stacking, a null list or description, or a modifier on a stat without storage, on a storage another of
  its modifiers names (Medic, HiveMedic and Vet share one), or whose amount, or amount times `MaxStacks`, is not finite; a term with no target or
  an unknown operation, a trait with an operation other than `Set`, two terms on one target and operation, or an amount not finite at
  `MaxStacks`. With no effect registered the tick step does nothing, and a save without effect keys makes, saves and hashes nothing. Engine API,
  not in the original.
- <a id="status-effect-observers"></a>**Status effect observers.** A system implementing `IStatusEffectObserver` (`Meitou.Simulation.Bodies`) receives
  `StatusEffectChanged(World, in StatusEffectChange)` once per successful operation on a character in the table, after its modifier entries change.
  The change gives `Tick`, `Character`, `EffectId`, `Kind` and the `Before` and `After` states (ticks left and stacks).
  `Applied` has no previous state. Applying a held effect again is `Reapplied` even if the values stay the same, as on a derived effect's refresh.
  `Expired` reports the timer running out. `Before.TicksLeft` counts clock steps before that tick, so it can be 2 under Slowshift.
  `Removed` reports an explicit `Remove` or `StatusEffects.Forget`,
  including a forgotten orphan id. Both endings have no new state. A call to `Forget` on attached stats reports even while the character is
  suspended for a tick. In that case the effect and its entries are already gone, but computed stats such as strength can still include its
  terms until the next active modifier update after `Inputs`. Detached stats, loading, unloading and ordinary countdown ticks send nothing.
  Calls run immediately in system order in serial phases, even during another system's `IWorldReady` before yours. Only read the world,
  record changes in your own state and defer gameplay actions to `Inputs`. No change is refused for its timing. One made while observers are being
  told (by another mod's hook answering an observer, say) takes effect at once and is told next, so all observers hear every change in order;
  the effects may then be past `After`, and `effect.On(world, character)` gives their state now. An observer that answers one change with over
  10,000 of its own is disabled (engine choice). A change made in a parallel phase, where mods should not change effects, is told at the commit,
  in slot order. Effects ending on one tick have all ended before the first is told.
  A throw disables that observer for the world and enters the state hash. For effects already present at load, read the character's stats in
  `ICharacterLoadedObserver.Loaded` with `effect.On(stats)`. **Verified** by `StatusEffectObserverTests` (lifecycle, modifier order, observer
  faults and isolation, parallel and nested writes, stats replacement, loading and table handoff). Engine API, not in the original.
- **Commands:** a mod's own `SimCommand` types, queued with `Enqueue` and handled in its system's `Inputs`. Every system's `Inputs` gets every due
  command (`World.RunInputs`), so a system picks its own by type. A type is its load context's: each mod loads its assemblies into its own context
  ([loading](#loading)), so another mod's command type, even from a copy of the same DLL in another mod folder, is a different type and does not
  match. A mod whose commands another mod's system should handle shares the type through a [dependency](modding-dependencies.md); otherwise each
  mod handles its own commands in a system of its own.
- **Commands while paused:** while the clock is paused the world applies the interface's commands between ticks
  (`World.ApplyPausedInterfaceCommands`: selection, orders, inventory, trade and the other game interface commands) and a mod's command waits
  for the next tick, unless its type implements `IPausedCommand` (`Meitou.Simulation`, a marker). Such a command is taken in that step, in
  queue order with the game's, and given to the `Inputs` of every system implementing `IPausedCommandHandler` (and the game's command systems),
  in system order, inside the step's serial input phase; no other phase runs and time does not advance, so the handler only applies its
  commands. Running, it is applied at its tick as any command. Without a handler system no command is taken early. A handler that throws is
  disabled with its fault in the state hash, as in a tick. Deterministic as the game's paused commands: same commands, same order, between the
  same ticks. Engine API, not in the original. **Observed** (scratch program, a bare world): marked commands reach the handler in queue order
  without a tick, unmarked ones and those of a world without a handler wait for the next tick; no test.
- **Player squads on AI packages** (`Meitou.Simulation.Ai`, [rules](simulation.md#autonomous-player-squads)): `SetSquadAutonomy(squadId, on)` lets
  the AI run a player's squad; then `ChangeAi(squadId, packageId)` and `StartContract(squadId, packageId, hours)` give it packages as dialogue's
  `change AI` / `AI contract` give an NPC squad's (both are ignored for a player squad that is not autonomous);
  `SetSquadPackages(squadId, [new SquadPackage(slot, packageId), ...])` sets several by slot (slots 0 to 1000; the board tries the highest slot
  first, a slot's in the order given, and chooses at once; `ChangeAi` is its one-package case in slot 0; an empty list, a slot out of range or an
  unknown package refuses the whole command with a log line; saved with the squad as `meitou packages`, [save](formats/save.md#npc-platoons-meitou-mapping),
  hashed while set; taken by NPC squads too); and
  `SetSquadHome(squadId, building)` its home: a town building's key (`TownBuilding.Key`, `x.y:instance`) or a player-built building's id
  (`BuildSite.Id`); null clears it. A player-built home in one of the faction's outposts makes the outpost the squad's town:
  going home, town work on the outpost's own machines, wandering between its public buildings, the gate guard's gate (guarded from
  inside) and sitting and reigning on its chairs and thrones use it; on its own walks the squad never unlocks a door or gate the player
  locked, and gives a chair up to the player's characters ([rules](simulation.md#autonomous-player-squads)). The player's orders and
  jobs come first. `SetSquadAutonomy(squadId, true, Independent: true)` makes it a squad the player does not lead: not selectable, no squad
  tab, no squad commands, not counted against `max squads` (for staff, caravans or companions with a will of their own; orders that name its
  characters still apply; refused for the last squad the player leads; `SetSquadAutonomy(squadId, true)` leads it again). Its menu has no
  inventory row, but a mod may open the inventory: a row of its own (`AddCharacterMenuVerbs`) queues `OpenLootOrder(selection, member)`, and
  the window works as an own character's (handing out a uniform, a dress code). **Observed** (2026-11-17, release 0.21.0, a test mod's row on an
  independent member): the window opened, armour moved into its slot was worn, and an item dropped on the member in the world went into its
  grid. Pass your mod's id as `Owner` (`SetSquadAutonomy(squadId, true, Owner: context.Id)`): a load without your mod running (not installed, refused or failed to
  start) gives the squad back to the player (autonomy, independence and home cleared, with a notice), so removing the mod never strands it; a
  squad switched on with no owner, as in a save from before `Owner`, stays as saved until a command names one (send `Independent: true` again
  with it to keep the squad independent). The switch, package, home and owner are saved with the squad. Off drops the package, the members'
  minds and the independence. Ids: `SquadManagement.PlayerSquads(world)`, `world.Buildings.All`, `PopulationData.Sites[i].Buildings`.
  **Observed** (2026-11-13, headless, two saves, 'Guard building, residents'): members without a job patrol, go home and lie in the home's beds, a
  move order takes them at once and they resume after it, and a re-saved game loads autonomous.
- **Job choice** (`Meitou.Simulation.Ai`; engine API, not in the original): `SetSquadWork(squadId, building)` gives a player's squad a work
  building apart from its home (a workplace key as `WorkSlots` takes; null clears it): its members on 189 / 190 work there while it has a free
  operator slot (189 only where it can really work), else not at all, wherever their home is. `SetSquadConduct(squadId, conduct)` sets
  `SquadConduct` flags (more may come): `GateInside` posts its gate guard (180) and the guards at the gate's posts on the town's side of the gate,
  as the game posts them at a gate the player built; `CloseDoors` closes a door or gate a member opened on a walk (the movement's own
  opening) once that member is through it, 20 past the leaf, with nobody else within 20 of it (left open after 60 s). Both are saved on the
  squad (`meitou work`, `meitou conduct`, [save](formats/save.md)), hashed while set, and cleared with the home when the autonomy's owner mod
  is missing at a load. A registered system implementing `IJobScoreFilter` is asked `Score(World, in JobScoreAsk)` for each workplace with a
  free slot a worker on 189 / 190 may pick in its work town (`JobCandidateKind.Workplace`; more kinds may come): the tick, character, task
  type, the workplace key, its BUILDING record id (a mod finds the stat it trains in its data) and the score, 1 as the game weighs them
  alike. The best wins, ties drawn by the game's own roll, so asking again names the same; 0 or below leaves one out. An assigned work
  building is not scored. Filters run in system order, each seeing the earlier answer, on any thread (the think picks too): quick,
  thread-safe, a pure read. A throw or a non-finite answer keeps the score; the filter is still asked for the rest of that tick, not from the
  next, and the fault enters the state hash. Without a filter nothing is asked.
- **Squads outside the faction size count** (`Meitou.Simulation.Factions`): `SetSquadUncounted(squadId, on, Owner: context.Id)` keeps a squad of
  the player's faction out of the `max faction size` count (`Squad.Uncounted`; recruiting, slave trading, `SpawnIntoPlayerSquad` and the squads
  screen's count use `SquadManagement.CappedHeads`), for townspeople, staff or followers a mod adds beside the player's own characters; the
  dismiss rule still counts everyone (`FactionHeads`). Several mods can each mark their own squads. Saved with the squad; a load without the
  owner mod running counts the squad again, with a notice. Engine API, not in the original.
- **Squad AI options per squad** (`Meitou.Simulation.Factions`): `SetSquadOptions(squadId, options, Owner: context.Id)` gives a squad of the
  player's faction its own squad AI options (`Squad.OwnOptions`, the `SquadAi` flags: sit when idle, sleep when injured, ditch items, share
  food, feed animals, heal, help and rescue allies, shoot first, heal neutrals, heal all, heal players, skip carried, the AI tab's Heal Carried
  unticked), which its members follow in place of the player's
  faction-wide ones (the AI tab still shows and sets the player's, so a led squad given its own no longer follows the tab); `null` gives it the
  player's again. Guards that should not sit, sleep in other people's beds or haul goods away, for
  example: `SquadAi.Feed | SquadAi.Share`. Every system that reads the options asks `SquadAiRules.For(world, cold)` (the character's squad's,
  else the player's), so a squad with none set behaves as in the original. A command naming another mod than the one that set them is
  ignored. Saved with the squad; a load without the owner mod running gives the squad the player's options again, with a notice. Cost: one
  squad lookup where an option is read (at decisions, and per character at the feed check). Engine API, not in the original.
- **Squad purses** (`Meitou.Simulation.Factions`): `SetSquadPurse(squadId, own, Owner: context.Id)` gives a squad of the player's faction its own
  purse (`Squad.OwnPurse`, its `Squad.Money`): its members pay an NPC-style purchase (a shopper buying from a building's stock) from it
  instead of the player's money, and a shop the squad owns keeps its takings in it, so a shopkeeper keeps its own earnings. The trade window
  pays from the player's money (into and out of this purse when the squad keeps a faction shop, below). Ending it pours what is left into the
  player's money. Saved with the squad; a load without the owner mod running ends it the same way, with a notice. Engine API, not in the
  original.
- **Shopkeepers of the player's faction** (`Meitou.Simulation.Trading`, engine rules: [simulation](simulation.md#shopkeepers-of-the-players-faction-meitou-only)):
  `SetSquadShop(squadId, on, Template, Owner: context.Id)` gives a squad of the player's faction a shop (a faction shop) the player's characters
  trade with in the ordinary trade window, as with an NPC trader. It trades while the squad is independent (`SetSquadAutonomy(...,
  Independent: true)`) and keeps its own purse: then every member that is awake and not fighting offers Trade in its right-click menu and trades
  on a quick right click. Put the keeper in a squad of its own to have one keeper.
  - Money: the shop's money is the squad's own purse, never the player's. The player pays into it and is paid from it at the ordinary prices,
    so trades with the faction's own shop make and lose no money for the faction; no fill or restock sets the purse. The command gives a squad
    without a purse one, empty and owned by no mod, so it stays with the squad when the mod is missing at a load; a purse the mod gave itself
    with `SetSquadPurse(..., Owner)` follows that command's rule. Fund the shop, if it should buy, by setting `Squad.Money` once `Squad.Shop` is
    set (that money is the mod's to give).
  - Stock: `Template` is the string id of a SQUAD_TEMPLATE for the terms (`buy mult`, buys stolen and illegal goods); an id that names none
    refuses the command (a log line, no shop). When the template is a trader's with vendor lists the stock is filled at once and restocked every
    `vendors refresh time` hours while a member lives: those goods are made from nothing, as an NPC trader's, and a restock replaces the stock,
    so goods the player sold to the shop are gone after it. Without a template the stock is the mod's: add items to `Squad.Shop.Stock`
    (`Inventory.Add`, items from `context.Population.Items.Create`) in a serial phase, one tick after the command.
  - NPC shoppers do not buy there (they buy only from shop counters in town buildings; the player's shop counters are that route).
  - A second `on` for a squad that has a shop only notes the owner and gives back a purse that was ended; end the shop first to change the
    template. Off, a load without the owner mod running (with a notice) or the player removing the emptied squad ends the shop: its goods go to
    the members, and what does not fit onto the ground (nothing is lost); the purse stays.
  - Several mods each keep their own shopkeepers: a command naming another mod than the shop's owner is ignored (one naming no mod can change
    any shop, as for the other squad settings). Saved with the squad. Engine API, not in the original.
- **Off-screen squads:** squads the player does not lead (`SetSquadAutonomy(..., Independent: true)`) are stepped as NPCs are when far from the
  camera and the led characters ([far cadence](simulation.md#far-cadence)), so a town's residents cost what NPCs cost. `SetSquadDormant(squadId,
  on, Owner: context.Id)` (`Meitou.Simulation.Factions`) puts a squad of the player's faction to sleep: its members ask for no zones round them,
  so their place unloads when nothing else keeps it, and while the far cadence runs they stand still away from the camera and the led
  characters (a town that sleeps while the player is away; the mod catches it up itself when it wakes, for example in `IWorldReady` or when
  the player comes near). Saved with the squad; a load without the owner mod running wakes it, with a notice. Engine API, not in the original.
- **Spawn customization** (`Meitou.Simulation.Population`, engine API, not in the original): a registered tick system implementing
  `ISpawnCustomizer` is asked `Customize(in SpawnContext context, SpawnOptions current)` before a fresh character's race, gender, appearance, and
  animal age are rolled across town residents, bar squads, roaming and mod platoons, wild squads, campaigns, slave squads, vendor and unique
  respawns, sandbox template spawns, and `SpawnIntoPlayerSquad` (player-configured new-game starts and single-record sandbox debug spawns are
  excluded). Called on spawn events only (not per tick), potentially from background population
  build threads, so implementations must be thread-safe and pure (read immutable snapshots updated during a serial phase). Customizers stack in
  registration order; returning null or `current` leaves the spawn unchanged with zero allocation. A customizer that throws or returns a non-finite
  or negative `Age` is disabled from the next tick and its fault enters the state hash. Zero allocation and skipped with a single check when no
  customizer is registered.
- **World hooks** (engine API, not in the original; serial phases): `PopulationSystem.RequestCampaign` queues a
  FACTION_CAMPAIGN against a town as a dialogue trigger does (the request pass then applies the game's gates); `PopulationSystem.SpawnPlatoon`
  adds an unloaded platoon of a SQUAD_TEMPLATE at a walkable point in a ring round a point, with a purse (and, with `maxMembers` above 0, at most that
  many members: the plan's first members, leader first, then whole slave squads that fit, kept whenever its squad is made again, saved and
  hashed); the `SpawnPlatoon(..., SpawnOptions)` overload takes the shared `SpawnOptions` record (`Money`, `MaxMembers`, `Female`, `AllowedRaces`,
  `RaceOverrides`), persisting its look overrides on `Platoon.SpawnOverrides` (saved and hashed only when set) so unloaded or regenerated mod
  platoons keep them; it loads like a roaming one, is
  kept off screen whatever the keep switches say (and stays loaded while a member lies knocked out in the loaded zones,
  [roaming](simulation.md#off-screen-tier)), is saved also before it first loads and loads back as the same roaming squad (-1 and nothing
  added when no walkable point is found); platoon ids are given anew at every load, so `Platoon.ModTags[context.Id]` holds one tag per mod
  (keyed by the mod's id, so several mods tag the same platoon without replacing each other's), saved and hashed while set, and
  `world.Platoons.FindByTag(context.Id, tag)` returns the first platoon in id order with that mod's tag (it looks through every platoon: call
  it at a load or an event, not per platoon per tick); the older `Platoon.ModTag` is one string shared by every mod (`FindByTag(tag)`); for
  the player's own squads and outposts, whose ids and town numbers are also given anew at every load, `Squad.ModTags[context.Id]` and
  `PlayerTown.ModTags[context.Id]` hold one tag per mod the same way, saved with the squad and on the outpost's town state; `PopulationSystem.SpawnIntoPlayerSquad` makes one
  character of a CHARACTER or ANIMAL_CHARACTER record as a new game makes the player's (a look rolled for the player's faction, body,
  starting items, name; a unique claimed as any spawn claims it) and adds it, standing idle on the ground at a walkable point, to a living
  squad of any player faction (the host's or a multiplayer clan's, `SquadManagement.IsPlayerSquad`), leading it when it has no leader. Only player squads: an NPC squad loaded from a save keeps only the save's members, so an
  added NPC would be lost at the next save or unload (`SpawnPlatoon` adds NPCs). `SpawnIntoPlayerSquad(world, squadId, recordId, at, age)`
  makes an ANIMAL_CHARACTER at that age, its stats multiplier and size ([animals](game/animals.md#ageing)), where the four-argument call
  makes the adult of age 1; a CHARACTER ignores the age; `SpawnIntoPlayerSquad(world, squadId, recordId, at, new SpawnOptions(Age, IgnoreCaps))`
  with `IgnoreCaps` skips the squad and faction size caps, as the original's birth through `createRandomCharacter` checks none, and also honors
  `SpawnOptions`'s look overrides (`Female`, `AllowedRaces`, `RaceOverrides`: `AllowedRaces` narrows the candidate race pools while preserving
  relative weights and falls back to the normal race roll when no candidate matches; `RaceOverrides` supplies explicit `RaceWeight(RaceId, Weight)`
  entries). It returns the character's id, or none and adds nothing for another squad, another
  record type, a point that is not finite or not walkable, an age that is not finite or below 0, a unique already claimed, or the recruit's caps
  (`max squad size`, `max faction size`); `PopulationSystem.JoinPlayerSquad(world, character, squadId)` moves a living character that is not the
  player's (a traveller who settles) into such a squad as a recruit joins (that squad's player faction, orders and class; no AI, jobs or uniform
  marks; written as a new member at the next save), leading it when it has no leader, and returns false, changing nothing, for another squad or
  character or at the same caps; a squad kept out of the faction size count (`SetSquadUncounted`) has only the squad cap for both;
  `PopulationSystem.Defect(world, character, faction, squadId)` moves a living, free NPC (not caged, not a slave) to another NPC faction
  (`Factions.Defection`), staying an NPC run by the AI: into a living squad of that faction made this session (a save's platoon keeps only its saved
  members), else (`squadId` -1) a new squad of its own from its old squad's template, at its place; the faction change of the original's dismissal
  (duties released; jobs, pending crimes and AI dropped; its order queue's front planned again; road preference the new faction's; uniform marks
  cleared); an animal only into a given squad. `PopulationSystem.DefectSquad(world, squadId, faction)` moves a loaded NPC squad and its platoon
  whole, keeping ids, members, home, town, purse, AI packages and squad memory (a conquered town's residents who change sides keep running it); its
  shop trades on the new faction's terms; members of its old faction change with it (duties released, pending crimes dropped, uniform marks the new
  faction's), slaves and captives of other factions keep theirs, and those its old faction owned become the new one's; the buildings it lives in
  keep their owner. `PopulationSystem.DefectPlatoon(world, platoon, faction)` (`Defection.DefectPlatoon`) is the unloaded counterpart (on demand
  when called by a mod; zero per-tick cost when unused): it moves an
  unloaded NPC platoon (stored, saved, or unmade) and its members, uniform marks, slaves and shop terms to another NPC faction, saving the new
  faction even over an untouched pre-cloned save base. `PopulationSystem.SplitUnloadedPlatoon(world, platoon, memberIndices)` (on demand when called
  by a mod; zero per-tick cost when unused) splits selected
  living, non-withheld members of an unloaded stored or saved NPC town platoon into a new independent unloaded platoon at the same town and
  position (no home building, shop, contract, regeneration, or parent link; the original keeps its home, shop, and remaining members, and both must
  keep at least one living non-withheld member; returns the new platoon id, or -1 during the parallel phase, for a player, wild, captive, campaign,
  dead or townless platoon, or on an invalid index selection; **Verified** by `UnloadedPlatoonDefectSplitTests`). Defect, DefectSquad and
  DefectPlatoon return false, changing nothing, during the
  parallel phase, for the player's faction, no faction or the current one as the target, and DefectSquad / DefectPlatoon for a squad or platoon of
  the player's, a dead or empty one, or one whose platoon is in the wrong load state, marches in a campaign, is declared dead, imprisoned or a
  nest's. The engine knows no vassals: a mod's vassal is a faction like any other, so its squads may defect to the faction it
  was copied from (or any NPC faction) and back; nothing remembers a former faction. A save writes the new faction for a save's own platoons and
  characters too (`faction stringID`, `owner faction ID`); character-state observers see each faction change; the `VisitTown` command sends a squad
  running a wandering trader package to a player town (an outpost, or the twin of a placed town of the player's faction, which sends it to that
  town, [player-faction towns](game/factions-squads-towns.md#player-faction-towns)) for a stay of N hours, counted from its first step there after the command (on the way it
  stops at no other town; it leaves a town that is not public at once, as any trader). Non-finite delays, hours, points and radii are refused.
  **Verified** by `ModHookTests` (synthetic
  world): the spawn ring, purse and refusals, a never-loaded spawn kept and reloaded with its tag, and the campaign queue.
- **Placing characters** (engine API, not in the original; serial phases and `IWorldReady`, once per event): `CharacterPlacement.Place(world,
  characters, at)` (`Meitou.Simulation.Movement`) puts living characters at a point at once (a start squad at its own place, a scene change, fast
  travel): the first on the walkable spot nearest it, the rest spread round it as a ground-click move order of that many spreads them, each on
  the ground there (the floor nearest the point's height), standing still with its fight, task, path and orders dropped as the Stop order drops
  them; carried characters come with their carrier. Outside a tick both state buffers are written, so a new game's camera, put on the first
  squad's leader after `IWorldReady`, sees the new place. A character carried or held in a bed, cage or on a pole is left where it is. It
  returns how many were put (0 for a point that is not finite or with no walkable spot near it). The zones round a far place load as after a
  long walk; nothing there is preloaded. `CharacterPlacement.WalkableNear(world, point, key)` is the spot search alone.
- **Placing buildings** (engine API, not in the original; serial phases and `IWorldReady`, once per event): `ConstructionSystem.PlaceSites(world,
  plans, complete)` makes a site of the player's faction for each `PlannedBuilding` as build mode's Confirm does (the town block, joining a player
  town or founding an outpost, walls joined, the town reassessed), without research's gate, a message or a build order. With `complete` each
  stands already, built with all its materials delivered (dismantling refunds them as for any finished building) and no completion message;
  doors, beds, seats and machines follow on the next step. Furniture is a second call whose plans name the building's site id as `Parent`, at
  absolute positions the mod chooses inside it. It returns the sites in plan order, null for a refused plan (not a BUILDING, a position that is
  not finite, blocked by a town), so a mod has the id for `SetSquadHome` and the outpost through `world.Buildings.FindTown(site.Town)` (tag it
  with `PlayerTown.ModTags`).
- **Taking over buildings** (engine API, not in the original; serial phases and `IWorldReady`): `world.Fixtures.TakeOverBuilding(world,
  building)` gives a town building (its key) to the player without emptying it, at no cost: the purchase's ownership change ([simulation](simulation.md)
  "Town house purchases": owner, doors and fixtures the player's, doors opened, private), what an earlier owner built in it and the loose items inside pass to the player (picking them up
  is no theft), the residents' camp on it goes, the squads living in it move out as from a bought house, and a shop squad trading from its
  containers moves its shop to its new home's containers, else to a squad stock (the old containers keep the goods; fill count and restock time
  carry over). A ruined house has nothing to keep and is taken as a purchase is (emptied, a construction site). It returns false, changing
  nothing, in a parallel phase, for a building of no town in the world, one the player owns, a wall or gate, and a ruin that is no house. Saved
  as player-owned with `meitou taken over` ([save](formats/save.md) "Taken over"), so a load keeps the owner and the contents. **Verified** by
  `BuildingTakeOverTests` (synthetic town, a house and a shop): the chest's contents and fixture owners kept, doors opened, the squad moved out
  with its shop off the building, and a save/read round trip of owner and contents.
- **Damaging town buildings** (engine API, not in the original; serial phases): `world.Fixtures.DamageBuilding(world, building, amount, attacker)`
  lowers a town building's condition (its key; 0 to 1 of whole, `Condition(building)`, 1 when none is kept) by `amount` for faction `attacker` (-1
  none); at 0 it becomes a ruin. `SetRuined(world, building, destroyed)` ruins one at once (condition 0) or stands a ruin up whole (a level-file
  ruin too, and a house an earlier owner left half rebuilt), registered again with its doors, fixtures and item slots. The squads living in a ruin a
  mod makes move out as from a building the player takes over (another house of their town for sale, never a ruin, else none), and a shop over its
  stock containers moves to their new home's, else to a squad stock, keeping its fill count and restock time; a squad away from the world then moves
  out when it comes back, and a save keeps who moved out and where to. A ruin goes as an override's does
  ([buildings](game/buildings-production.md#ruined-by-residents): its doors, furniture and item slots with what they hold; drawn, pathed and lit
  as a ruin). `CanRuin(world, building)` says which they take: a building of a registered town that is not the player's and has a ruin (a
  `destroyed mesh`, or a wall gate); the calls return false, changing nothing, for any other, in a parallel phase, for a ruin (damage) or one
  already in that state. A registered system implementing `ITownBuildingObserver` (`Meitou.Simulation.Locks`) hears `BuildingDamaged(World, in
  TownBuildingDamage)` (condition now, amount lost, attacker) and `BuildingRuinChanged(World, in TownBuildingRuin)` for every town building that
  becomes a ruin or stands again once the world is ready, an override's included (not a load's restored state), after the change; a throw disables
  both for that world. Saved: the condition as `meitou condition` ([save](formats/save.md) "Building condition"), the ruin as `destroyed`, a
  ruin stood up with `meitou stood up`; a load keeps what a mod did under a town override too. A town override resetting the zone makes
  its buildings whole again. The selected building's Condition bar shows the share.
  **Verified** by `TownBuildingDamageTests` (synthetic town): refusals, damage to a ruin and back, the notices, the residents and their shop
  moving out, and save/read round trips of the condition, a ruin and a stood-up level ruin.
- **Placed-town lifecycle.** Register an `ITownLifecycleObserver` (`Meitou.Simulation.Population`) with `ModContext.AddSystem`.
  `TownLoaded(World, in TownSiteNotice)` sees a committed site, including a site with zero residents. `TownUnloading` sees the loaded site
  before captive or resident teardown. An unfinished or cancelled build produces neither callback. Read
  `world.SystemOf<PopulationSystem>()!.Data.Sites[notice.Site]` during the call. The index is world-local. Its `InstanceId` identifies a
  placement across compatible saves when nonempty and unambiguous. A TOWN record can have several placements.
  Both callbacks run serially in system order, including loading-screen steps without a tick advance. Read world state in the callback and
  queue commands for changes. A throw disables both callbacks of that registration for the world. After all world-ready callbacks, already
  loaded sites are reported once in site order. Tools using this hook call `World.TellReady` on their accepted world.
  A system added through `World.AddSystem` after readiness (before the first tick) hears future transitions only. Its first notice can be an unload.
  A version change has its own `ITownSwitchObserver` notification. An offscreen override produces no residency event. A load that selects an
  override reports the committed version under the same placement identity. `TownUnloading` announces the start of teardown. If native teardown
  throws before resetting the site, a retry can announce unloading again.
  World disposal ends delivery without individual unload notices. Generated nests and standalone player outposts have separate lifetimes.
  Placed fixtures have registered, but shops can stock later and machine storage can restore on first use. A resident may outlive the site's residency.
  **Verified** by `TownLifecycleTests`, `PopulationTests` and `HeldDeadPlatoonLoadTests` (streaming, a failed build, an override and save restoration).
- **Withheld residents** (engine API, not in the original; serial phases; `Meitou.Simulation.Population.WithheldResidents`): a mod that puts
  its own squads in a town's place takes single members of the town's own squads out of the world. `Withhold(world, character, modId)` removes a
  living member of a town squad (not the player's, a roaming or campaign squad's, or a unique) as its squad leaving the world would, keeping it
  on `Squad.Withheld` (a new leader follows when it led); false, changing nothing, otherwise (also for one already withheld: a resident is the
  first mod's to withhold, and only that mod's `Release` gives it back). Never killed or despawned: a save writes it as a
  member (a loaded save's platoon keeps it as a member that left), and when its squad leaves the world it is stored with it marked
  (`StoredMember.WithheldBy`), so the squad comes back without it, still withheld. Not saved as withheld: after a load the mod withholds it
  again once its town is loaded (`ITownLifecycleObserver`), and without the mod it is back. A loaded save's platoon keeps it the same way
  (`SavedMember.WithheldBy`). A squad whose every member is withheld is not taken for wiped (no regeneration, no despawn): a platoon's leaves the
  world at once and is not made again until one is given back. `Release(world, modId, site = -1)` gives the mod's back (a loaded squad's where it
  stood, an unloaded one's with its squad, made once its town is in the world); `Of(world, modId, site)` lists those of squads in the world.
  **Verified** by `WithheldResidentsTests` (synthetic town, fresh and from a save: across an unload, released loaded and unloaded, a squad
  withheld whole, the leader withheld, a save's character count, refusals).
- **Town overrides** (engine API, not in the original; serial phases; [simulation](simulation.md) "Town overrides"): `PopulationSystem.CheckOverrides(world,
  site)` runs a town's `override town` list now, as its zone's load would; `ApplyTownVersion(world, site, townId)` puts a TOWN of the mod's choice
  in its place (null or the town's own id: back to its own record, residents made afresh; also for a held town or one of the player's faction); both
  refuse a town that is loaded or loading, or whose zone is active, and return false, changing nothing. `HoldTown(site, held)` keeps the zone load
  and the off-screen look from choosing a new version for a town the mod drives (not saved: hold it again in `IWorldReady`), and refuses a town
  another mod holds in its name; `HoldTown(site, context.Id, held)` takes the hold in the mod's own name so only that mod releases it (also not
  saved; `IsTownHeld(site)` and `TownHoldOwner(site)` report the current hold). A registered system implementing
  `ITownSwitchObserver` (`Meitou.Simulation.Population`) hears of every change as a `TownSwitch` (site, old and new TOWN, null the town's own, the
  unloaded platoons of the old version left homeless, off screen or at load); during that call it may move each with `RehomePlatoon(world, platoon,
  site)`, which puts an unloaded town platoon at another unloaded town at once as a guest (no travel; it keeps its characters, uniques and purse,
  leaves its shop, home and any old-town bed or cage, is not in the host's pools, does not stop the host making its own residents, is left alone by
  the host's later changes; saved, its members come back round the host's centre), and those still homeless when every observer has heard are
  despawned (with Towns change far away off, as in the game, they are refused when they would come back instead). `OffscreenSwitches` counts changes
  made off screen. `ApplyTownVersion(world, site, townId, keepResidents: true)` changes the town without emptying it: its own platoons stay its
  residents under the new version, in their homes, with their characters, uniques, purses, shops and factions (move them to the new owner's
  with `DefectSquad` first), its zone is not reset, non-human buildings, fixtures and item slots take the new version's owner while human-owned
  buildings stay untouched, and the observers hear the change with an empty homeless list. The new version makes
  residents only as any town does: none for a town made once, its own at the next load of one never made or made with
  nobody in it (a ruin). Refusals are the plain call's. `ApplyTownBuildings(world, site, keepBuildings)` (on demand when called by a mod; zero
  per-tick cost when unused) applies the current version's building swaps, layouts, resident ruins and non-human ownership across previously loaded
  zones of an unloaded town, skipping every human-owned building, leaving as they are the buildings a mod ruined or stood up with `SetRuined`, and keeping the structure and contents of any building key in `keepBuildings` (false
  during the parallel phase or for an unknown, loaded, loading or active-zone town). `PopulateEmptyHomes(world, site)` (on demand when called by a
  mod; zero per-tick cost when unused) houses and spawns the current version's residents into the free standing homes of a loaded town only (keeping
  existing building layouts), skipping human-owned buildings, ruins and unfinished rebuilds, ruin-only templates, and homes already occupied by a
  loaded, regenerating or unloaded kept resident squad of the town; newly populated homes are stamped with their resident template and transferred to
  their resident faction (returning how many non-empty squads were spawned; 0 for a town that is not loaded, during the parallel phase, or when no
  eligible home is free). All town-override helpers run on demand or at town load/switch events, with zero per-tick cost when unused.
  A town of the player's faction makes no residents, as in the game (its bar squads still come).
  `population.AllowGuestResidents(world, site, context.Id, allowed, excluded)` lets residents of other factions into one: its resident pick
  then houses the entries whose template names a faction that is not the player's and not in `excluded` (faction string ids; an entry naming
  none would be the player's and is skipped), in the buildings the player was not given (bought or taken over; the AI keeps those homes
  and the town's artifacts go to them by the same rule, `FixtureRegistry.KeepsResidentsOut`); checked each time the town
  makes residents, and a town whose new residents are still to be made has its homes laid out for them again. Saved with the town in the
  mod's name ([save](formats/save.md) "Guest residents"), read before the loading screen makes the town; a load without that mod releases it
  with a log line. True for the town's current value too; false for an unknown town or one another mod flagged. **Verified** by
  `OffscreenOverrideTests`, `TownHoldAndKeepTests`, `KeptTownBuildingsTests` and `PopulateEmptyHomesTests` (synthetic towns): a kept change brings
  the same squads back, and no second set, at the next load and after a save;
  a player town makes nothing unflagged, and flagged only the admitted faction's squad after a save and a load, released without the mod; a
  guest keeps its house there though the town's faction, the player's, owns the house's door.
- **Town claims** (engine API, not in the original; serial phases; [simulation](simulation.md) "Town claims"): `PopulationSystem.ClaimTown(world,
  site, context.Id, claim, keepResidents = true)` changes who owns a placed town and which squads it is filled with while the town keeps its TOWN, so
  no replacement TOWN record is needed. A `TownClaim` names what changes, each null keeping the version's own: `Faction` (a FACTION id, or a clan's),
  `Residents` with `ResidentsOverride`, `DefaultResident`, `BarSquads` and `RoamingSquads` (`RecordLink`s of SQUAD_TEMPLATE ids with v0 to v2 as in
  the TOWN's lists; an empty list: none). A null claim releases the town. Whatever reads the town (guards, shops, laws, campaigns, relations, the map,
  prices) sees the claimed owner and lists; there is no claim for "no owner" (name a faction of the mod's own). The claim lies over whatever version
  the town is: an override that takes its place meanwhile keeps the claimed owner and lists (`HoldTown` keeps the version too). With `keepResidents`
  the people, buildings, stock and interiors stay as they are, also in a town that is in the world; the people keep their factions (`DefectSquad`
  moves them), and the claimed squads come as the town next makes any. Without it, as with a change of version, the residents are made afresh at the
  next load, the zone is reset, and the squads left homeless go unless an observer moves them (one that is out in the world then goes once it left
  it); the town must be away from the world. New owners' building swaps are never made in a town that is in the world: call `ApplyTownBuildings` once
  it is away. It also lays the homes out for the squads the town has now, and a home belongs to the faction of the squad it is laid out for: call it
  again after a release or another claim that keeps the residents. Buildings a human faction owns stay its, with their contents. A town claimed for a
  human faction (the player's or a clan) is that faction's town as one the game data gives it: it has the town panel, its power and research, its
  ruined houses can be rebuilt, and it makes no residents and takes none (`AllowGuestResidents` admits others). Those it was claimed with keep their
  homes and shops, and the camps round them (a squatter's campfire, seats, beds and trash) while somebody lives there. The owner takes a camp away for
  good (its loose items stay on the ground) with Clear camp on the house's panel, Dismantle on one of its pieces, or by starting to rebuild the ruin
  it stands in; the mod does with `ClearTownCamp(world, site, context.Id, building)` (null: the camp at the town's centre; `cleared: false` lets it be
  laid at the next load). Another owner, or the claim's release, brings the camps back at the next load. When a claim, or its release, gives that town
  to someone else, its buildings go with it, with what is stored in them, while those the faction bought, took over or built stay its (an outpost
  round the built ones); a change of version still leaves a human faction all it has. False, changing nothing, for an unknown town, an empty mod id, a
  town another mod claims, a claim of nothing or naming a faction or squad the world lacks, a release by a mod that has none, the parallel phase, and
  a town being loaded or waiting for its zone; true for the claim already in place. `TownClaimOf(site)` and `TownClaimOwner(site)` read it. Saved with
  the world in the mod's name ([save](formats/save.md) "Town claims"); a load without that mod releases it with a log line.
  `ITownSwitchObserver.TownClaimed` hears each change as a `TownClaimChange` (mod, claim and owner before and now, homeless platoons). Nothing runs
  per tick. **Verified** in the live game and with synthetic towns: claims for another faction and for the player, given back, in the world and away,
  through saves, and in Co-op and Free Clans.
- **Driving NPCs** (engine API; serial phases): `PopulationSystem.HoldPlatoon` stops a roaming platoon's trips and its
  stand-in's travel (it still unloads, and despawns as any platoon but a mod's spawn). `HoldPlatoon(world, platoon, context.Id, held)` takes
  the hold in the mod's name: only that mod sends or releases it, another mod's hold (named or not) refuses it, and it is saved with its goal
  whenever the platoon is saved (PLATOON keys, [save](formats/save.md#npc-platoons-meitou-mapping): a mod's spawn, a campaign's, a squad once
  made; a town's roaming stand-in never made is not saved, and its town makes a new one); a load without that mod running releases it, with a
  log line. The
  unnamed `HoldPlatoon(world, platoon, held)` is not saved (find the platoon by its tag and hold it again after a load) and refuses a platoon
  a mod holds in its name. `PopulationSystem.SendPlatoon` sends a held platoon's stand-in off screen toward a point or a living character (by
  the roads, at the stand-in travel speed, stopping within the roam arrival radius; null stops it; cleared when the hold ends), with the mod's
  id for a named hold; a named hold follows its character again after a load when the character had a lasting id (Character ids, above) when
  it was sent, and again whenever that character leaves the world and comes back. `population.DespawnPlatoon(world, platoon)` (on the
  population system) takes a platoon out of the world for good as the game takes one it does not keep (its characters, made or not, vanish
  where they stand; its uniques are free again; a save's platoon is left out of the next save), and refuses a town's own, the player's, one
  being made, the parallel phase and the off-screen fights (a death observer told of a fight's dead). The hold is off screen
  only (**Observed**, by reading `AiSystem.MindAndCrowd` and `PopulationRoaming.StepTrip`): loaded, a held platoon's members run their package's full minds as any platoon's, and the mod steers them with orders (Ordering
  characters, below; a member whose package follows its leader follows an ordered leader), a chooser goal in the package, or a package change
  (`ChangeAi`, `StartContract`). The `EndContract(squadId)` command ends a running contract as its hours running out would (a `StartContract` of the
  same package after it starts it afresh; the game ignores a start of the contract already running), and `StartContract { AnyRange = true }`
  lets the contract's assault take its target wherever it is, not only within the manoeuvre mode's reach (about 6517 units for ROAM_FAR;
  saved with the contract). **Verified** by `ModHookTests` (synthetic world): a held stand-in, travel to a point, the contract's end and restart,
  and an any-range target taken past the reach. A chooser goal's act-out (below) drives its character with what the engine's own duties use:
  `TaskStart.Walk`, `CharacterOrders.Sneak` on `Orders` (speed, sight and spot meters follow it for any faction), `LockSystem.Picking.Step` (books the Burglary
  a witness answers), `LockSystem.WorkSpot(world, fixture, from)` (where to stand to work a fixture's lock and how near counts: a door's
  side nearer `from`, out from the leaf, within `DoorWorkReach`; a container's use node nearest `from`, any other fixture its own place, within its `UseRange` plus `Reach`),
  `CrimeSystem.Pickpocket`, `CarrySystem.BeginPickUp` / `BeginPutDown`, `ArrestSystem.TakeOver(enslave: true)` (a guard takes the carried
  body to a cage as its faction's slave), `AggroSystem.Spotted` / `Unseen`. `CharacterCold.FedTo` is a free hunger level that comes before the
  game's rule (not saved), for a captive the mod's squad carries. `CharacterCold.ContestedSneak` makes the player's characters spot that
  character while it sneaks as NPCs spot the player's: the view cone, the light and its stealth less the looker's perception
  ([contested sneaking](game/perception.md#contested-sneaking)); not saved, so a mod sets it again after a load (setting it every step is cheap).
- **Taking a wild squad** (engine API; serial phases): `population.DraftSquad(world, member)` gives the homeless squad `member` is in to a mod: a
  squad of a loaded sector, which is no platoon to hold or send, becomes one, its characters left as they are, and its sector may make another. The
  platoon has no home town and is in no town's pool, no campaign takes it or a `special leader` in it, and it is kept off screen like a mod's spawn
  and saved. Hold, send, tag and despawn it as any other (Driving NPCs, above); let go, its stand-in stays where it is, or follows its employer if
  hired. A homeless squad a save brought back has a platoon already, which becomes the mod's (no `PlatoonChanged` notice: it was there). Returns the
  platoon's id, the same one when asked again, so mods share a squad and a named hold settles who sends it. -1, with nothing changed, for a
  character out of the world (one of a squad kept in an unloaded sector too), a squad still being made (in its `CharacterSpawned`), a town's,
  nest's, player's, roaming or campaign's squad, members split off another squad, one a mod or a dialogue made outside the sectors, one of no
  faction, one with nobody alive and free, one occupying a town, slaves or their master (wherever his slaves are), the parallel phase and the
  off-screen fights. **Verified** by `WildTests` (synthetic sectors).
- **A platoon kept back to be made afresh** (`Platoon.Regenerate`, `Platoon.AwaitsLeave`; read them, never set them): a save's platoon of a
  `regenerates` template whose town or nest still stands, coming into the world with only its dead, is not declared dead but marked and kept
  unloaded, its dead lying (`HoldsDead`). While its place is wanted (in the loaded area, or its town's zones active for a town's own) it is not
  made, whatever a mod's hold or `SendPlatoon` asks; once it is not wanted the mark clears, and the platoon is made afresh when it next comes
  in. Not saved. A mod steering a platoon that never loads can read `AwaitsLeave` to tell this from a fault. **Observed** by reading
  `PopulationRoaming` (the unloaded platoons' step and `HoldsDead`); the original's behaviour is under `regenerates` in
  [factions, squads and towns](game/factions-squads-towns.md).
- **Platoon notices** (engine API, not in the original): a registered system implementing `IPlatoonObserver` (`Meitou.Simulation.Factions`)
  receives `PlatoonChanged(World, in PlatoonNotice)` for each platoon `Added` (a town's pool, a campaign, a split or a mod made it, a campaign or a mod drafted a homeless squad, or a town
  kept its squads on as stand-ins or loaded; not the platoons a save brings, though those whose characters are made at its first ticks are
  told `Loaded`), `Removed` (with `Gone`: `Despawned` by the engine, `LostFight` with `By` the winner's id, `NoMembers`, `Dropped` for a
  save's stand-in a town replaced, `ByMod`, `Other` (also a drafted homeless squad back in its sector as a squad of no platoon); the platoon object is no longer in `World.Platoons`, and a loaded platoon removed gets no
  `Unloaded` first), `Loaded`, `Unloaded`, and `Arrived` when a held platoon's stand-in reaches the goal its mod sent it to (for a followed
  character, the route goal, which may trail the character by up to 200; off screen only; told once per sending, saved with a named hold). The
  platoon is to read: change it through the population's API. They are
  told once a tick on the tick thread after the slow world, in system order: the registry's changes in the order they happened, then the
  loads and unloads since the last tick in id order. The observer may read the world, change its own state and call the population's serial
  API (spawn, hold, send, despawn); what that changes is told the next tick. While one is registered, the world notes each change as it
  happens and looks at every platoon's loaded state once a tick; with none it notes nothing. One that throws is disabled for that world (a log
  line; the fault enters the state hash).
- **Off-screen fight rules** (engine API, not in the original; [simulation](simulation.md#off-screen-tier) "Fights far away"): a registered
  system implementing `IOffscreenFightRule` (`Meitou.Simulation.Population`) is asked `Judge(World, Platoon first, Platoon second)` before
  the switch makes two hostile stand-ins fight, `first` the one looking for a fight and its enemies within reach asked about in id order until
  one is not skipped: `Fight` (no say), `Skip` (they do not fight; the first looks for its next enemy within reach, and they may meet again at
  a later check), `FirstWins` or `SecondWins` (the engine settles the
  losses as for a win it drew). Every rule is asked: one `Skip` skips the fight; otherwise the winner the rules name wins when they agree, and
  the engine draws it when they disagree, so the answer does not depend on load order. Asked only while the switch is on, every 2 s, for
  enemies within 300 of each other. A rule reads the world and changes nothing in it; one that throws, answers no verdict, or adds or removes a
  platoon is disabled for that world (a log line; the fault enters the state hash), and a fight whose platoon was removed does not happen.
- **Roads** (engine API; any thread, read only): `PopulationSystem.Data.Roads` (`RoadNetwork`, `Meitou.Simulation.Towns`; null without a
  level) is the road graph off-screen squads travel by, built once per world from the loaded level's ROAD records, those mods add or change
  included, and never changed after. `JunctionCount` and `JunctionAt(j)` are its junctions, numbered from 0 in the order the roads first name
  them (roads naming one ROAD `start` or `end` number meet at one junction where their ends lie within `JunctionReach`, but that record number is not
  the junction's), `Count` its roads, `RoadAt(r)` a road's record id, junctions and `length` (the cost a trip pays),
  `RoadsAt(j)` the roads ending at a junction, and `PointsOf(r)` its points (X/Z). `NearestRoad(at, within)` is the nearest road point within
  a distance (its road, share of the way along, point and distance), and `RoadsNear(at, radius, list)` fills a list with the roads that pass
  within a radius, in road order: the roads a town or base of that radius sits on. `Route(from, to, roadPreference)` is the trip the
  engine's own stand-ins take. Both searches look at the grid cells their distance covers that hold roads, so a large one costs more, up to
  the whole network.
- **Goal types in data**: a data mod lists an AI_TASK whose `enum` is a number of the mod's own (1000 up) in its AI_PACKAGE records. Without
  the code mod such a goal loads (`AiTask.From` keeps any number) and is never chosen: it has no behaviour, so its desire is 0. The code mod's
  system, in a serial step, finds who has the goal now:
  `AiSystem.WeighsGoal(world, slot, type)` (the lists the chooser weighs: the role's list of the running package, the obeyed squad's
  slave list, the race's `AI Goals`, in the hour's window), or per squad `PopulationSystem.GoalDuty(world, squad, role, type)` (public, from
  `world.Systems`; the running package's role list in the hour's window, a campaign squad's phase package included) or `GoalsOf`, the role from
  `AiSystem.RoleOf(world, squad, id, cold)` (a member standing in for a leader who is down takes the leader's). Only the chooser moves them: a chooser goal of that type (below), which the chooser weighs against the
  package's other goals, or an order (Ordering characters, below).
- **Chooser goals and jobs** (`Meitou.Simulation.Ai`, [rules](simulation.md#engine-goals) "Code mods' goals"; **Observed**, by reading
  `ChooserRegistry`, `ModGoal`, `DutyGoals` and `AiSystem`): `AddGoalType(type, name)` and `AddJobType(type, name)` claim task type numbers from
  1000 up, one owning mod per number across both (a mod may claim one number as both, so it can be its goal type and its act-out's row); a job's
  `name` is shown in the jobs panel and on the Goal line (Mod jobs above), a goal's is for log lines and notices (the HUD's Goal line shows the
  AI_TASK record's name). A registered system implementing `IChooserOwner` gets `Register(ChooserRegistry)` once when the world is
  made, in system order, and calls `Goal(type, IModGoal)` for a goal type, `Jobs(type, IJobSource)` for a job type its mod claimed, and
  `JobWork(type, IJobSource)` to add extra fallback work to any job type (a game job such as `TaskType.JobBuilder` or another mod's job). For
  `JobWork`, the type's own contributor is always asked first, and extra contributors are asked in registration order only when earlier contributors
  cannot run (or when the type has none), tracking their own running tasks; several mods may register `JobWork` for the same type, each
  fault-isolated as `Jobs` is, with `Stop` sent only to the contributor that started the task. A type not
  claimed (for `Goal` or `Jobs`), another mod's or registered twice, or a call outside `Register`, throws, and a throw drops everything that system
  registered, with a log line, and stops the system (Tick systems above). A system added later (`World.AddSystem`) registers job contributors only.
  - **Who weighs a goal:** a character whose lists hold an AI_TASK of that `enum`: an NPC's running package role list, its race's `AI Goals`, its
    faction's `AI Goals` while its squad runs no contract, or the slave list of the squad it obeys; a player character's faction's `AI Goals`
    (an animal's race's too) and its autonomous squad's package roles (`AiSystem.OwnGoals`, `PlayerOwnGoals`). It is weighed beside the
    engine's goals by the record's tier (`classification`) and hours, the list's weight and the running goal's continuity (x1.25); the type has no
    commitment or crowding. Without the code mod the goal is inert.
  - **`Desire(in ModGoalAsk ask)`** is the whole desire (0 or below: not wanted), asked in parallel with other characters' asks, on the
    asker's own partition. The ask is a read-only `ref struct` that cannot be kept or captured: `Slot`, `Id`, `Type`, `Targeting`; the asker's own state this tick
    (`Self`, `ref readonly`), `Faction`, `Role`, `PlayerSide`, `IsAnimal`, `Carrying`, `InCombat`, `Orders`, `RunningRow`, `Running` (this goal
    holds it now); another character's state as of the last finished tick (`TryPrevious`, `FactionOf`); its squad (`SquadId`, `Leader`,
    `MemberCount`, `Member(k)`, `Town`, `Package`); `Relation` and `IsHostile` of two factions; `Tick`, `Hour`, `GameHours`, `Seed` (for
    `Rng.Hash`); `Record(stringId)`, the merged game data. Answer from it and from the mod's own state that only its serial steps change; work a
    costly answer out in the mod's serial step and keep it in its hashed state. `mod-check` runs the determinism check on it
    ([Determinism check](#determinism-check)).
  - **`Start(World, in ModGoalStart ask)`** (slot, id, squad, type, `targeting`): the winner stands idle on row 14 Idleness (not on the goal's
    number) and `Start` is called serially, in slot order, in the tick it wins or the next, while the chooser still holds the character for it. It
    finds its own target and starts the act-out with a row of the mod's own and `TaskSource.Goal` (`TaskStart.Walk`, `ProductionSystem.SitOn`),
    and answers true: the goal then holds the character, the chooser keeps weighing it with the continuity, and the AI runs the character while
    its task is the act-out (the task `Start` left running, or a goal's task started since). False starts nothing: the type weighs 0 for that
    character for four think periods. The HUD's Goal line shows the AI_TASK record's name while the goal holds the character.
  - **Ends:** `End(world, slot, id, type, ModGoalEnd why)`, serial, in the tick the end is seen or the next: `Displaced` (another goal won, or
    a job for a player character; the engine stops a task still the act-out's: a walk stands, another ends through its handler), `Order` (an
    order's task starts, or it changes faction), `Replanned` (a knock-out, death or pick-up, an order on the body, a new mind, the goal's plan
    over with its hours), `Taken` (it
    flees, fights or is caged, or another system's task replaced the act-out), `Gone` (it left the world). Drop what the act-out holds and leave
    the task alone. A fight takes the character over this way: `Displaced` when Self preservation or a combat goal wins on the chooser, `Taken`
    when another system starts the fight first. `End` comes once per `Start` that answered true, but not after `ModGoals.Done(world, slot, type)`,
    which ends the goal by the mod's rule (a task still the act-out's stops as for `Displaced`), nor for a dropped goal (Faults below).
    `ModGoals.Holds(world, slot, type)` tells the mod's serial step whether its act-out goes on (false once the goal is dropped); both throw in a
    parallel phase. Nothing is saved: after a load no goal holds anyone and no `End` comes for the goals held at the save, so a mod that saved
    its act-outs finds them by `Holds` being false; the chooser starts the goal again.
  - **Faults:** a `Desire` that throws or answers a number that is not finite at tick T is still asked by T's other threads and not from T + 1,
    and no start of it is asked from T; a `Start` or `End` that throws stops it at once. The first fault is logged with the mod id and the goal
    type, gives the player a notice and enters the state hash. A faulted goal, and the goals of a system the world stopped (Tick systems above),
    are dropped: the mod is called no more, and the characters they hold are let go with no `End` and no handler (a walk on the act-out stands)
    and choose again.
  - **Jobs:** the chooser's job passes ask the contributor of a job type for each listed job of that type, for any character with a job list (Mod
    jobs above). **Observed** in `DecisionSystem.StartPick`. A server can keep a running task without asking `CanRun` twice.
    A new `Start` still gets a fresh check. The world drops a contributor whose call throws. The first fault is logged with the mod id,
    the player gets a notice and the fault enters the state hash.
  - **Desire filters:** in `Register`, `chooser.DesireFilter(IGoalDesireFilter)` filters the chooser's desires of every task type, the
    engine's and the mods', for every character (a system added later may register one too). `Desire(World, in GoalDesireAsk)` gets the tick,
    the character, the type, a `GoalDesireKind` and the desire, and answers the desire to use: `Goal` (a list goal as the goal scorer weighs
    it, before the list's weight, crowding and continuity; a bed goal whose bed search found no bed is not asked), `PlanStep` (a row on the
    way of a plan, 0 or below a dead end, such as getting out of bed once healed), `Order` (the order queue's front, which leaves at 0 or below,
    and the second list), `Job` (a job of the list that could run, `Job` its index, asked as 1: 0 or below passes over it), `HeldScore` (the current goal's whole score
    this think, after weight, crowding, continuity and commitment, with `GoalDesireAsk.HeldScore` the score that type was held at after its last
    scoring as the current goal, NaN the first time or after a load; the answer is what it competes with and is held for the next, as the
    original AI keeps its current goal's score: SquadAutonomy's patrol decay is the answer max(0.0001, held x 0.95)). Filters run in
    registration order, each seeing the desire the earlier ones left, on any thread (the think is parallel): quick, thread-safe, a pure read. A
    throw or a desire that is not finite keeps the desire; the filter is still asked for the rest of that tick and not from the next, and the
    fault enters the state hash. Raising a goal's desire from 0 can pick a goal that then finds nothing to act on. Engine API, not in the
    original. **Observed** by a scratch run (not in the repo): an unchanged answer keeps the town's hash on 1 and 4 threads; 0 for the bed
    goals leaves every bed empty at night.
- **Ordering characters** (`Meitou.Simulation`, [order queue](simulation.md#order-queue); **Observed**, by reading `World.GiveOrder` and
  `PlayerOrders.Give`): `world.GiveOrder(actor, row, target, site, point, queued)` gives a player character or an NPC an order through the one
  queue the player's orders use, with the parts the menu's verbs give. The row is one a system owns as an order (the rows `World.CanOrder`
  answers for; a mod's own row is not one). `TaskType.MoveCusOrdered` to `point` is the player's move command for that one character (a
  prisoner's waits queued in its cage, a sleeper gets up, a follow order ends, an animal a building keeps out goes past its first door); any
  other row is given as a saved order of that row is loaded, with its owner's detail (an attack is the player's pick, a lock order a walk to its
  row's work) and readying (`IOrderOwner.LoadDetail`, `Restored`). Without `queued` it replaces the queue. Serial phases only (it throws in a
  parallel one); between ticks the start is written into the state the next tick computes from, as the paused step's commands are. It answers the check of the order's start when it is the only order queued and the character takes orders now: `Run`,
  `Blocked` (with the text the player's order would show) or `Gone` (it left the queue); else `Run` (queued). `Gone` too for an actor not in the
  world or a row no system owns (nothing queued). An order the actor lacks the arm or the kit for answers `Blocked` with `OrderCheck.Refused` and
  changes nothing: its queue stays, with or without `queued` (`OrderRefusal`; `CanOrder` answers false with the same text). On a server a `queued` order for a character that has 100 orders answers `Blocked` and is not
  queued. An NPC's front starts only while its chooser runs (it has a squad and is not carried, out
  cold or dead), else it waits queued; its start ends a goal holding the character (`ModGoalEnd.Order`), and the chooser takes the character
  back once the queue is empty. `CanOrder` asks the same without giving. Engine jobs given as orders (engine API): `TaskType.FindWeapon` (8, no
  target) runs the original's `AI::findWeapon` from the character (`CarrySystem.FindWeapon`) and picks up the ground weapon it finds (row 3,
  worn into a free slot), or for a character that is not the player's loots the body it finds (a player character's takes the ground pass
  only); gone once it carries a weapon or nothing is found; one find per order. `TaskType.EatTargetAlive` (220, a target) eats a live caged
  occupant at its cage, or a body down or dead on the ground where it lies, through the cannibal goals' own job (bites, barks, limb loss, death
  report), for any character; it stays the queue's front while the meal goes on, another order ends the meal, and an order's meal resets no
  town's kill timer. Carrying is the lift orders (`LiftPersonPlayerOrder`, `KidnapOrder`). `world.GiveOrder(actor, row, OrderOptions)` gives
  the same with the parts in an options record (`Target`, `Site`, `Point`, `Queued`; room for more) and per-order options: `Reach`, the distance from
  the target within which the order's job starts its work (at a cage, past its `use range`) in place of the row's own; read by 220 (the meal's
  `CaptiveSettings.Reach`, 15), the other rows keep theirs. A reach not finite or below 0 throws. It goes with the order (`OrderEntry.Reach`), is
  hashed with the queue and the job, and is saved as `meitou tjobR<i>` ([order queue](formats/save.md#order-queue)); an original plugin's widened
  eating trigger (50) is such a reach. **Observed** (2026-11-24, scratch check on a vanilla save: a downed body 45 away, eaten from 45 with
  `Reach = 50`, from 16.8 without; the reach saved and read back; the same state hash on 1 and 4 threads).
- **Moving from the old hooks** (the hooks are gone; a mod built on them gets the notice under [Versioning](#versioning)):
  - `IDecisionOwner` with `DecisionSystem.Register(source)`: a chooser goal (`ChooserRegistry.Goal`) or an order (`World.GiveOrder`);
    `DecisionSystem.RegisterJob(type, source)`: `ChooserRegistry.Jobs(type, source)`.
  - `INpcGoalOwner.RegisterGoals(NpcGoals)` with `Register(type, goal)`: `IChooserOwner.Register` with `ChooserRegistry.Goal(type, goal)`.
  - `INpcGoal.Desire(world, in NpcGoalAsk)`: `IModGoal.Desire(in ModGoalAsk)`, still asked in parallel, reading through the ask.
  - `INpcGoal.Start` setting `Engaged`, walking and answering true: `IModGoal.Start` walking and answering true; the goal holds the character.
  - Done by stopping the task, clearing `Engaged` and setting `Replan`: `ModGoals.Done(world, slot, type)`.
  - Releasing for a fight: nothing to do; `End(Displaced)` or `End(Taken)` is called (Ends above).
  - `CharacterCold.Engaged` to keep the AI off an NPC while the mod walks it: an order (`world.GiveOrder(id, TaskType.MoveCusOrdered, point: p)`)
    or a chooser goal whose `Start` walks it; the order or the goal holds the character.
  - A serial step taking a package's members for a goal of the mod's type (the duty route): a chooser goal of that type in the package's role
    list; the chooser decides when it wins.
  - `HoldPlatoon` to put a loaded platoon's members on the engine's routine and walk them: the hold keeps only its off-screen half (no trips,
    `SendPlatoon`); loaded members run their package, and the mod orders them (`World.GiveOrder`), adds a chooser goal to the package, or
    changes the package (`ChangeAi`, `StartContract`).
  - Player characters weigh a mod's goal type in their own lists and their autonomous squad's package.
  - `AiMind.ModGoalAsk`, `ModGoalStarted`, `ModGoalRow`, `ModGoalTick`, `ModGoalBackoff` and `AiBehaviour.Mod`: `ModGoals.Holds(world, slot,
    type)`.
  - `IDecisionSource`, `DecisionStep`, `DecisionSystem.Sources` and `JobSourceOf` are internal: a job type's contributor is the mod's own
    `IJobSource` (`ChooserRegistry.Jobs`).
  - `AiMind.Engine` and `EngineGoals`: gone with the engine minds (`HoldPlatoon` above).
  - Gone with nothing in their place: `PopulationSystem.PendingTalk` and `AnnouncementPatience`, `FirstAidSettings.AutoReach`,
    `Platoon.OrderCooldown`, `AiMind.CaptiveOffers`, `LockSystem.ReleaseTimeout`; the host's `ModHost.TryTakeFactoryNotice` is
    `CodeModFaults.TryTakeNotice`.
- **Workplace slots** (`Meitou.Simulation.Ai`; the system from `world.Systems` or `Find<AiSystem>()`): `AiSystem.WorkSlots(building)` answers a
  workplace's operator slots as `WorkplaceSlots(Held, Max)` (`Free`): `building` is its `TownBuilding.Key` (a town building's `x.y:instance`,
  an outpost machine's site id), `Held` the AI workers holding it, explicit operators on the town or outpost machine and the mods' workers,
  `Max` its `max operators` (the BUILDING record's value unless below 0, else its functionality's); null for a building that is no workplace
  of a town or outpost the AI looked at. Read only, in the serial phases. `AiSystem.HoldWorkSlot(world, building, worker)` holds a slot for a
  mod's worker: counted in
  `Held` at once and in every pass after, so the AI's workers leave it (false for a worker not living, no such workplace or no free slot); one
  hold a worker, moved by holding another building; `ReleaseWorkSlot(world, worker)` lets it go, as the worker leaving the world or dying does
  at the next pass. Hashed while any; not saved (hold again after a load). Serial phases only. Engine API.
 
- **Speech bubbles** (`Meitou.Simulation.Dialogue`; `Find<DialogueSystem>()`): `Say(world, who, text, seconds = 0)` shows a line over a
  character as an ambient line is (normal font; 0 seconds: 2 + 0.12 x its length), replacing its line on show. Not hashed or saved; like
  any line on show it keeps the character from starting another until it ends. Serial phases only. Engine API.
  `Say(world, who, text, SpeechOptions)` returns whether it was said and takes `Seconds`, `Large` (the announcements' font),
  `Interrupting` (fades over a longer range, stays on screen), `Facing` (a character the speaker turns to once, unless down or carried),
  `Logged` (also written to the dialogue log), `OnlyWhenFree` (not said over another line or in a conversation) and `Holds` (default true;
  false is background talk the game's conversations may start over). `IsSpeaking(who)` (a line on show, or the NPC or next speaker of a game
  conversation), `IsInConversation(who)` (either side of the conversation window, or in a bubble conversation), `LineOnShow(who)` and
  `StopSaying(who)` (takes down a mod's line, never the game's) read and clear the state. `StartChain(world, turns, options)` says
  `SpeechTurn(speaker, text)`s in order across any characters, the first at once and each next one when the last line's time and its
  `PauseAfter` are up (an empty text only waits; a line taken down early moves on after the pause alone). A speaker waiting for its turn is
  not held, so the game's conversations and reactions come first. A turn waits out a game line still on show over its speaker; one whose
  speaker is gone, dead, out cold or talking in a game conversation (either side of the window, a bubble conversation's NPC or speaker; not
  only being spoken to) stops the chain, or with `SpeechChainOptions.OnDropout = Skip` is skipped; `WaitSeconds` first waits that long for an
  out cold or talking speaker. `ChainStatus(id)` gives `Running` (until the last line's time and pause are up), `Finished` or `Stopped` with
  the turns done, the skipped turns and why, and `StopChain(id)` stops one (the last 64 ended are kept; `Unknown` after that). Chains step in
  the serial slow-world step, cost one check per tick while none runs, and are not saved or hashed: a loaded world has none and ids start
  again from 1.

- **Seats** (`Meitou.Simulation.Production`; the system from `SystemBuildContext.Find<ProductionSystem>()` or `world.Systems`):
  `SitOn(world, slot, seat, row, source)` puts a character, the player's or an NPC, on a chair or throne through the player's Use order's
  act-out (the original's sitting is its operate task, [chairs](game/ai-tasks.md#town-goals)): it starts `CharacterTask.Operate` through
  `TaskStart.Start` with `row` (the mod's own, 1000 up; a lower one throws) and `source` (`TaskSource.Goal` for a goal's act-out), so
  the character walks there, sits on the seat's origin facing its way (the Bench facing switch applies), plays its sitting clip, gets hungry at
  the seat's `hunger rate` and trains its `stat used`. `seat` is a town seat's id (`world.Fixtures.SeatSpots`: the chairs and thrones of the
  loaded towns' buildings, with record, position and owning faction) or a complete building's in `world.Buildings.All` whose functionality is a
  chair or throne, of any faction. `CanSit(world, slot, seat)` gives the same answer without starting anything; it changes nothing in the world
  and logs nothing, so a mod picks a free seat with it. `SeatAnswer`: `Seated`; `NotASeat` (also a destroyed seat, a null or empty id);
  `Taken` (someone rests on it, the AI's sitters included but not a member of an AI-run squad living in an outpost, who gives the seat up, or another
  character is on an operate task for it, walking there included: one sitter per seat, whatever its `max operators`, unless registered for
  [furniture use](#furniture-use), where up to `max operators` sit on distinct allowed nodes); `Unable` (dead, down, carried,
  carrying someone, fleeing, in a bed or cage, or not of the human repertoire: animals, crawlers, one staying low); `ShutOut` (at the call, its
  building is shut to the character as to a player character's walk:
  no lock is picked or cut for it, though one whose faction bashes doors may bash its way in; or the character stands in a shut building with no
  way out; a door locked during the walk is the walk's business). Any answer but `Seated` logs a line naming the row, once per row, seat and
  answer, and changes nothing, except a `Taken` from `SitOn` when the operate task started but found no node left on a registered seat: the
  character's previous task has then already ended. A character already on that seat on that row is left as it is. Both run in the serial phases only and throw in a
  parallel one: a mod's serial step or `Inputs`, a chooser goal's `Start`, `IWorldReady`; never a goal's `Desire`, so
  work free seats out in the mod's serial step and keep them in its state. A character in a fight leaves it, as for any start (it may be drawn
  back in at once).
  Who may be seated: a player character, an NPC the AI holds now (`AiSystem.Holds(table.Next[slot], cold)`), or one
  its chooser goal's `Start` seats (the goal then holds the sitter). A character another system holds (a conversation, a trade, an arrest, a
  duty, another mod's goal) is taken from it, so do not seat one. Outside a goal the AI holds no
  character on the operate task, so a seated NPC stays seated, only Self preservation takes it over, and the AI takes it back
  once the seat ends; a goal's sitter is the goal's until another goal wins (`End(Displaced)`, the seat stopped). A player character seated
  outside a goal is decided again at its next choice (an order, a job, a goal that wins); one a goal seated stays while the goal holds it.
  A successful explicit seating holds the seat against autonomous sitting, including during the walk; the next schedule drops an idle claim on it.
  Mod-directed use does not test the seat's public flag or the idle-seat filters below. If an existing town sitter makes `CanSit` answer `Taken`,
  reserve the seat against autonomous use and retry after its claim has been released. Explicit users still compete through `CanSit` / `SitOn`.
  The task ends `Done` if another non-yielding resting character occupies the seat, or when the seat
  or its building is gone (destroyed, dismantled, its town unloaded); `Replaced` by any start (an order, a fight, a job, another mod's seat; do
  not seat again a character another start took); `Stopped` by `TaskStart.End(world, slot, TaskEnd.Stopped)`, which is how the mod stands it
  up. Seating a character already on that row's operate task again (another seat) starts it anew with no `End`: the handler sees a second
  `Start`. A knock-out, a death or a lift stands it with no handler, and an unreachable seat is tried again and again as the Use order's, so the mod
  also checks its sitters in its own serial step (alive, not down or carried, `Running` still its row, running `Operate`) and gives up by its
  own clock. With a handler of its row (`Register(row, handler)`) that handler takes the operate act-out's place: call
  `tasks.Of(CharacterTask.Operate)`'s `Start` and `End` from it, or the character never walks or sits (its task is left as the one the start
  ended). Tasks are not saved: after a load the character stands where it sat and the townspeople may take the chair. At `IWorldReady` a
  town's seats and an NPC are often not in the world yet (a town's seats come as it loads, NPCs a few hundred ticks later), so a mod that
  keeps its sitters (by `LastingId`) seats them again from its serial step once `LastingIds.Find` finds the character and `CanSit` no longer
  answers `NotASeat` (one still at its seat sits at once). Without a call nothing changes; a seat that had no machine gets the one the Use order
  makes (`World.Machines`, hashed; a town seat's is not saved, a built chair's is saved with its building, as the Use order's). Engine API, not
  in the original.
- <a id="furniture-use"></a>**Furniture use** (`Meitou.Simulation.Production.FurnitureUse`, `FurnitureNode`, `IFurniturePolicy`; `ModContext.SetFurnitureUse`):
  registers a BUILDING record for multi-user shared furniture across machines, training dummies, seats, and beds. Unregistered records pay one
  boolean check (`World.Furniture.HasRegistered`) and zero allocations, and behave exactly as vanilla.
  - `SetFurnitureUse(new FurnitureUse(buildingRecord, [...]) { MinUsers = ..., WaitSeconds = ... })` is called during `Initialize`:
    `Nodes` gives per-node rules matching the record's `NODE_USE` instances by index (in ordinal instance-id order) or by `FurnitureNode.InstanceId`
    (resolved at registration against the building's `NODE_USE` instances; unknown or duplicate instance ids throw): `Priority` (lower fills first,
    ties broken by nearest distance), `Clip` (optional per-node animation clip overriding the functionality's clip), `Private` (true: only members
    of the building's owning faction may take this node), and `FaceNode` (when false, the default, machine/training operators face the building
    origin and seat sitters face table-aware seat facing plus `node yaw`; when true, both face the building's physical placement yaw plus `node yaw`,
    ignoring nearby table attraction on seats). `MinUsers` (default 1) and `WaitSeconds` (default 30 game seconds) apply to
    operable machines and training dummies only (rejected on seats, beds, turrets, automatic machines, or above `max operators` / node count). Last
    mod in load order wins per building record (matching FCS load order; replacements are logged); register an `IFurniturePolicy` system to compose
    rules across mods.
  - **Node reservation (`World.Furniture`)**: machines, training dummies, seats, and beds share one unified reservation registry. Each user claims an
    allowed free node when starting to use or entering the piece and keeps it until leaving or losing eligibility (entry gates on orders, jobs,
    `CanSit` / `SitOn`, implicit sitting, autonomous town sitting across bar relaxation, staying home, sitting around, and reigning, `HomeBedClaims`,
    `SquadAutonomy`, `AiSystem.LieDown`, and `FindBed` / `EnterBed` / `BedSystem` turn users away cleanly when no allowed node is free). Autonomous
    townspeople and explicit player/mod sitters share free nodes on the same registered seat; when all nodes on a player-outpost seat are full, any
    explicit sitter (an order, a job or job-list worker, implicit sitting, `SitOn`) displaces one yielding autonomous player-outpost sitter rather
    than clearing the whole bench. `IIdleSeatFilter` still applies to
    autonomous claims alongside `IFurniturePolicy`. After a save load, physically placed users (including resting autonomous sitters) are seeded onto
    their standing/sitting/lying nodes before walkers claim so slot order never steals an occupied spot.
  - **Minimum crew and waiting**: on registered machines and training dummies with `MinUsers > 1` (or an `IFurniturePolicy`), arrived non-hauling
    operators stand at their nodes and wait until the crew is ready (HUD shows `"Waiting for coworkers"` or a policy's `WaitGoal`, work and XP pause
    with progress kept). Job-list workers give up after `WaitSeconds` and mark the site unreachable for `ConstructionSystem.UnreachableSeconds`;
    direct player orders keep waiting.
  - **Synchronized clips**: registered machines, training dummies, seats, and beds keep a shared clip clock (`CharacterCold.OperateClipStart`) across
    local simulation, dedicated-server animation proxy, and replicas so coworkers, sitters, and bed-sharers stay in step (operators at the clip's own
    `play speed`, sleepers at the bed's flat rate). `ModClip` still takes precedence.
  - **Composable policies (`IFurniturePolicy`)**: any system registered via `ModContext.AddSystem` implementing `IFurniturePolicy` participates
    dynamically across registered furniture (`AllowsNode`, `PriorityOf`, `ClipOf`, `CrewReady`, `WaitGoal`). All policies run in system order with
    fault isolation (a throwing policy keeps the prior answer, logs once, is disabled from the next tick for that world, and its fault enters the
    state hash); any refusal in `AllowsNode` or `CrewReady` wins so one mod cannot undo another. `AllowsNode` may run concurrently from parallel AI
    bed searches, so implementations must be pure reads of tick-settled state.
  - **Querying active users**: `ProductionSystem.FurnitureUsers(world, siteId, list)` (serial phases only) fills `list` with
    `FurnitureUser(Character, Node, Arrived)` for every active user of a machine, training dummy, seat (including autonomous sitters on registered
    shared seats), or bed fixture (`Node` -1 when unregistered).
  Not saved or hashed: registrations come from mods on startup, and reservations, wait timers, and clip clocks rebuild cleanly after load. Engine
  API, not in the original.
- **Autonomous seat reservations** (`Meitou.Simulation.Ai.IIdleSeatFilter`): register the system through `ModContext.AddSystem`.
  `Allows(World, in IdleSeatAsk)` is asked for each chair or throne considered or held by sitting around (275), reigning (255),
  bar relaxation or staying home. `Seat` is the built site's id or the town layout seat id used by `CanSit` / `SitOn` (null for a spot
  without a seat id); `Building` and `Spot` also identify the location, and `Character` identifies the prospective sitter.
  Return false to keep the seat for a mod's own guests or another activity; keep reservation state in the mod, and release it when done.
  All registered filters are asked in system order with the accumulated `Allowed` answer; any refusal wins, so one mod cannot undo another.
  The filter runs on any thread, concurrently: pure reads of tick-settled state only. A throw keeps the previous answer and disables the
  filter from the next tick; faults enter the state hash. Keep reservations in serial phases, save them with the mod if they should persist,
  and do not use `CanSit` or `SitOn` inside the filter. This is not an exclusive reservation between explicit users.
  For a built seat in an outpost, `BuildSite.Public = false` (the owner can set it with the Open to public toggle) is a persistent, unconditional
  idle-seat opt-out; its containing building must also be public and open. `PublicUse` is the independent production and storage access
  flag, private by default; it is not used for idle sitting. Private homes in placed towns keep their resident seating behavior unless a filter
  reserves a seat. Existing autonomous seat claims are revalidated before movement each tick; new claims are found on the package cadence.
- **Character loaded.** Register `ICharacterLoadedObserver` (`Meitou.Simulation.Bodies`) through `ModContext.AddSystem`.
  `Loaded(World, in CharacterLoaded)` receives a live `CharacterId` (slot and generation) in this world. In the callback,
  `world.Characters.IsAlive(notice.Character)` checks the committed generation. Read hot state from `Previous[slot]` and the name,
  optional inventory and existing `LastingId` from `Cold(slot)`. `NameOf(id)` and `world.LastingIds.Find(lastingId)` resolve against
  the writable buffer. Immediately after a swap they can return an empty string or `CharacterId.None` for the newly committed character.
  Use `Cold(slot).Name` and `Cold(slot).LastingId` here. Observation never assigns a lasting id. `LastingId.IsNone` is valid.
  The accepted world reports initial residents once in slot order after the world-ready pass. A restored player can be resident then.
  A saved NPC in a deferred platoon is reported when activation actually creates its live generation. A stored character returning from
  streaming gets a new live id and can carry the same lasting id. Headless hosts open delivery with `World.TellReady` on the accepted world.
  Later admissions are delivered in insertion order at the next successful tick, population-loading step or paused boundary. Each native
  setup must finish, including its squad and equipment work. In a serial tick-system call, registered dialogue effect or registered item use,
  raw table insertions belong to the individual invocation. An exception that reaches its setup boundary excludes its unfinished insertions.
  A nested native spawn that has already finished stays pending. Each item handler completes setup on a normal return of either true or false.
  A mod that catches its own exception and returns normally signals completion to the engine. Gameplay changes already made follow their
  usual rules. The generation must still be resident at delivery. An earlier removal can produce only the existing
  removal notice. Several deliveries can share a tick. A town can become ready before its residents or their inventories.
  Callbacks run serially in system order on the thread driving that world's step. Copy values during the call and enqueue commands for changes.
  Starting another tick, loading step or paused update inside a callback is unsupported. A throwing registration is disabled for the world.
  Registration after readiness gets future deliveries without replay. World replacement and disposal end the old stream. A discarded candidate
  produces no admissions. **Verified** by `CharacterLoadedTests` (generated residents, save restoration, a registered handler fault around a
  nested native spawn, and an unchanged state hash).
- **Character observers** (`IKnockoutObserver`, `ILimbObserver`, `ICarryObserver`, `IHeldStateObserver`, `IFactionChangeObserver`,
  `IRecruitObserver`, `IEquipObserver`, `ICharacterRemovedObserver`): any `ITickSystem` implementing one or more of these interfaces is notified
  serially in slot order after the slow world (and when a character leaves the table, before `ICharacterRemovedObserver.Removed` fires while the
  character is still readable). Each runs with zero overhead when unregistered; the first observation of a character captures its baseline
  without emitting spurious events. Observers may read world state and update their own hashed state, and must not mutate characters or other
  world state (use commands); a throwing observer is disabled for that world and its fault enters the state hash. A `HeldStateChange` says how
  the hold changed (`Cause`, `HeldCause`) and who did it (`By`): leaving a cage or restraint `Released` (someone set the prisoner free: a
  jailer, the player's order, a liberator), `Bought` (bought free; `By` is the player's character who paid), `Lifted` (carried out of an
  unlocked cage), `GotOut` (out of an unlocked cage by itself) or `Bailed`; a body another carried to a bed and laid in it, `LaidIn` (`By` the
  carrier); anything else (into or out of bed by oneself, a cage entry, a mod or script changing the hold, a restored save's carry link) is
  `Other`. Not saved. **Verified** by `TaskStartTests` (set free, got out, lifted out, laid in a bed) and `CharacterObserverTests` (the
  notice, and a hold a mod clears). A lost limb's `LimbChange`
  says how the engine cut it off (`Cause`, `LimbCause`): `Blow` (a landed blow, bolt or execution; `By` is the attacker), `Wound` (a wound
  worsening, at the Frequent dismemberment setting), `Eaten` (an animal eating a downed character), `Rack` (a torture rack),
  `Surgery` (a mod's `LimbSurgery`, a prosthetic taken off by it too; `By` is who the mod names); anything else (a mod or script setting the state or
  calling `MedicalState.Sever`, a prosthetic taken off, a loaded save) is `Other`. Not saved. **Verified** by `CharacterObserverTests` (a blow, the
  rack and a mod's change). Engine API, not in the original.
- **Dialogue choices** (`IDialogueChoiceFilter`, `IDialogueChoiceObserver`): any `ITickSystem` implementing `IDialogueChoiceFilter` is asked
  serially before `DialogueSystem.Choose` runs a player's reply; returning `true` claims the choice (ending the conversation without running
  vanilla effects or advancing). `IDialogueChoiceObserver.ChoicePicked` runs serially for every dialogue choice. Faulting hooks are disabled for
  that world and enter the state hash. Engine API, not in the original.
- **Audio modulation** (`ModContext.SetAudioModulation`, `ModContext.ClearAudioModulation`, `AudioModulation`): modulates active sound playback
  rate/pitch (`0.1` to `4`), low-pass muffle coefficient (`0.01` to `1`), and volume gain (`0` to `2`). Applies to world and ambience sounds by
  default, with optional flags for music (`AffectMusic`) and UI (`AffectUi`). Thread-safe; multiple mods compose multiplicatively for rate/gain
  and by minimum for low-pass, published lock-free to the audio thread. Engine API, not in the original.

## Data mods

Some shapes need no code: a race's anatomy of any length, extra or missing parts, and parts of a new type such as a tail are plain records
([bodies of other shapes](game/character-stats.md#bodies-of-other-shapes-meitou)). A WEAPON of the unarmed `skill category` fights as fists with
martial arts and is worn on the body's skeleton ([worn unarmed weapons](characters.md#worn-unarmed-weapons)).

## Fixed record ids

The engine finds these records by string id, or by name (the name before any translation, `GameRecord.BaseName`; marked "by name"). A data
mod that changes the game (a conversion) edits them in place rather than removing or renaming them. "Original" means the original game uses the
same id or name: it is a literal string in `kenshi_x64.exe` 1.0.68 (**Observed**), and the linked doc gives its use and how that was
established. Where the last column is filled, it is what Meitou does without the record.

| Id | Record | Used for | Source | Without it |
| --- | --- | --- | --- | --- |
| `204-gamedata.base` | FACTION Nameless | the player's faction | original ([factions](game/factions-squads-towns.md)) | a new game throws |
| `45550-gamedata.base` | SQUAD_TEMPLATE "startoff- Wanderer squad" | a start that makes nobody | original ([ui-screens](game/ui-screens.md)) | |
| `5359-gamedata.base` | RESEARCH `_Default Start` | a start that lists no research | original ([buildings-production](game/buildings-production.md)) | |
| `5369-gamedata.base` | DIALOGUE_PACKAGE | a player character's dialogue without its own or a faction's | original ([dialogue](game/dialogue.md)) | |
| `1233-gamedata.base`, `5006-squad.mod` | FACTION Tech Hunters, SQUAD_TEMPLATE "Wandering Squad" | a dismissed character's faction and squad | original ([ui-screens](game/ui-screens.md)) | without `1233`, the faction `nofac` |
| `nofac` | FACTION No Faction | a dismissed character's faction without `1233`; a building's owner when none | original ([buildings-production](game/buildings-production.md)) | |
| `3943-gamedata.base` | FACTION Wildlife | a spawned squad's faction when nothing names one | original ([factions](game/factions-squads-towns.md)) | no faction |
| `518-gamedata.base` | FACTION Cannibals | their cages' tutorial | original ([ui-screens](game/ui-screens.md)) | |
| `5344-gamedata.base` | AI_PACKAGE "Slave only squad" | a slave split off a squad | original ([factions](game/factions-squads-towns.md)) | |
| `1866-gamedata.base` | ITEM Raw Iron | the furnace's iron measure | original ([buildings-production](game/buildings-production.md)) | |
| `580-gamedata.base` | ITEM Building Materials | a BUILDING's `build materials` cost | original ([buildings-production](game/buildings-production.md)) | |
| `584-gamedata.base` | ITEM Fabrics | armour's `fabrics amount` | original ([buildings-production](game/buildings-production.md)) | |
| `RESEARCH_TEMPLATE`, `BLUEPRINT_ITEM_ARMOUR`, `BLUEPRINT_ITEM_GEAR`, `BLUEPRINT_ITEM` | RESEARCH, ITEMs | the gear blueprints' research and their look | original ([buildings-production](game/buildings-production.md)) | research without the template's values; the look `BLUEPRINT_ITEM`, without it no blueprint item |
| `1057-gamedata.base`, `1058-gamedata.base` | WEAPON_MANUFACTURER and model | the weapon factory's fallback | original ([factions](game/factions-squads-towns.md)) | the picked manufacturer |
| `913-gamedata.base` | weapon model | a weaponsmith's model name with none found; a weapon critical with no model above | original ([ui-screens](game/ui-screens.md), [buildings-production](game/buildings-production.md)) | no name; the critical's model at level 0 |
| `917-gamedata.base` | WEAPON_MANUFACTURER | a CHARACTER without `weapon level` | original ([characters](characters.md)) | no weapon (a loadout note) |
| `5460-weather.mod`, `18003-gamedata.base` | WEATHER Default, BIOME_GROUP NONE | a season without weather; the region never named | original ([weather](formats/weather.md), [ui-screens](game/ui-screens.md)) | |
| `360-gamedata.base`, `742-gamedata.base` | MATERIAL_SPEC | a building part's and a town's material fallback | original ([runtime-materials](formats/runtime-materials.md)) | |
| `5370-platform_otto.mod` | BUILDING_PART | the character editor's platform | original ([characters](characters.md)) | no platform |
| `55393-Newwworld.mod`, `95425-sfx.mod` | EFFECT, AMBIENT_SOUND | corpse flies | original ([character-stats](game/character-stats.md)) | no flies |
| `GLOBAL CONSTANTS` (by name) | CONSTANTS | every game constant | original ([character-stats](game/character-stats.md)) | the first CONSTANTS record |
| `blank squad` (by name) | SQUAD_TEMPLATE | a new squad of the player's faction | original ([localisation](formats/localisation.md)) | the squad names the template `blank squad` with no record |
| `player_town_template` | TOWN | the player's outposts | original ([save](formats/save.md)) | foliage cleared 2000 round an outpost |
| `blank personality` | PERSONALITY | a character with no personality of its own or its faction's | original ([dialogue](game/dialogue.md)) | none |
| `4442-Newwworld.mod` | BIOMES ForestLand | its ground relief at a third of the depth | Meitou (render choice) | nothing scaled |
| `44428-rebirth.mod` | ITEM Empty Rum Bottle | its bottle drawn empty | Meitou (render choice) | drawn as other bottles |
| `3384-TwoStorey.mod` | BUILDING Storm House | the bar behind the character editor | Meitou | no bar (a log line) |
| `44856-rebirth.mod` | SQUAD_TEMPLATE | that bar's barman and guard | Meitou | none |
| `18919-Newwworld.mod` | TOWN The Hub | that bar's patrons (its `bar squads`) | Meitou | none |

## Harmony

- With code mods enabled the JIT warm-up (`JitWarmup`) starts only after `Initialize` returns. Tiered compilation is off, so a caller
  compiled before a patch keeps any inlined copy of its target. Started that late, it compiles the game's code (its renderers first) before the
  simulation's: the title's first frames are near. **Observed** (one code mod, 655 mods): the title's first warm-up frame went from 1.8 to 1.0 s.
- **Observed** ([Harmony docs](https://harmony.pardeike.net/articles/patching-edgecases.html)): an inlined method cannot be patched; the
  patch silently does nothing. Patch methods large enough not to be inlined, or their callers. `Rng` helpers are `AggressiveInlining`.
- **Observed** (2026-11-04, scratch run): Harmony finds a patch method again by module identity, so the same DLL file loaded by two mods
  makes their patches resolve to one copy. A helper library copied into several mods must not hold patch methods; a framework shared
  as a [dependency](modding-dependencies.md) loads once and may.

## Determinism contract

Mod systems and patches obey [simulation](simulation.md) "Threading": parallel phases write only their partition's `Next`, read
`Previous` and the grid, send cross-character effects through `EffectBuffer`; randomness through `Rng.Hash` with the mod's purpose;
no `World` access outside the tick (tick-ahead runs on `Meitou.Tick` during the draw); outside input goes through `Enqueue`. Violations
break golden hashes and any future replay. Nothing in the API can stop a patch; the check below finds most offenders.

### Determinism check

`meitou-tools mod-check <save folder> [--ticks n] [--threads n] [--mod <mod folder>]...` (`tools/Meitou.Tools/ModCheck.cs`, shipped in
the release zips beside the game) loads a save
headless with the enabled code mods, or only the `--mod` folders (their code; their records join the data only when enabled), and runs
it three times: twice on one thread and once on `--threads` (default 4), for `--ticks` (default 600). It compares `World.StateHash`
right after the load and after every tick, and reports the first difference of each pair with the parts of the state that differ there
(characters, squads, platoons, the player, ..., the hashed systems, the hooks' faults: `World.StatePartNames`) and the `IStateHashed`
systems, a mod's by id and name. One-thread runs differing points at unseeded randomness or the clock; thread counts differing, at a
threading mistake; runs differing right after the load, at something a run leaves behind that the next load does not reset (a static
field, or game data the worlds share). On a difference after a tick it then takes a close look: it runs both again to that tick, hashes
each part after each serial step of it (inputs, schedule, think move and act, commit, slow world: `World.AfterPhase`), and names the
first step that differs, the characters that differ (slot, name, record, faction, squad; `CharacterTable.SlotHash`) and the fields of the
first that differ, both runs' values side by side (read by reflection from its hot and cold state and what that owns, floats to the
last bit). It says when a run comes out differently the second time, the new runs differ at an earlier tick, or the difference does not
come back. Last, it runs the game without mods: if that differs too, the fault is the game's.

- Combat hashes its tick's state only from its slow world on (it swaps its buffers there), so a combat difference shows at that step.
- The field listing holds fields the hash does not read too: across thread counts some can differ without being the cause.

- Walkability is the open terrain, not the navmesh (whose zones load on threads), paths are answered in the tick and the population works
  in it, so runs repeat; the world differs from play in where characters walk.
- The parallel phases cut slots into partitions of at least 32, so a world under 64 characters runs them as one partition and cannot show
  a threading mistake; the command warns.
- It sees only hashed state: a mod's unhashed state, or a patch that changes nothing hashed, passes.
- **Observed** (2026-11-04, win-x64, three saves): a clean scratch mod passes; a mod rolling `Random.Shared` in
  `SlowWorld` differs from tick 1 in both comparisons and is named; a mod whose `Act` writes one field from every partition differs only
  across thread counts once the population passes 64 characters (tick 152) and is named; the game alone agrees.
- **Observed** (2026-11-20, win-x64, two saves of 22 and 75 characters, a scratch mod planting each fault from tick 100): a `Random.Shared`
  nudge to one character's field is named by step (slow world), character and field with both runs' values; a roll into the mod's hashed
  state by part and system; an unguarded write from every partition only across thread counts, the close look saying when the new runs
  differ at another tick or agree; a first run that changed faction relations makes the later runs differ right after loading, in
  `AggroSystem`. A clean 600-tick check takes as long as before.

## Versioning

- A mod compiled against a member or type the game removed or made internal fails where the runtime binds it (a `MissingMemberException`,
  `MemberAccessException`, `TypeLoadException` or `ReflectionTypeLoadException`, unwrapped from a reflection call, a static constructor or a
  parallel loop's `AggregateException`): at load (its types, its `IMod`, `Initialize`, its data phase), in a system factory, or at the first
  call that uses it: a system phase, a task handler, a registration, `IWorldReady`, a goal, a job contributor, an observer or filter, a combat
  move, an item use, a dialogue code, a wear rule or look hook, a hit feed, a building event feed, a pose or camera modifier, a stats panel
  contributor, a faction list arranger, a key action, a debug row, a setting, its
  save data, an interface extension's registration. The mod gets one notice for the session, `Mod <id> was built for another version of the
  game and needs an update; it is stopped and the rest of the game goes on.` (`CodeModFaults.Tell`), in place of the fault's own notice; what
  faulted is refused, stopped, dropped or skipped by its own rule, and the game runs on (**Observed**, by reading `CodeModFaults.Tell` and its
  callers).
- A Harmony patch on an internal the game renamed, removed or re-signed counts the same (`CodeModFaults.HarmonyCannotBind`). **Observed**
  (2026-11-25, scratch app, net11.0, Lib.Harmony 3.0.0-rc.7; `PatchAll`, a class processor and `Harmony.Patch`): Harmony throws them itself
  (`Source` `0Harmony`), bare from `Patch`, else wrapped in a `HarmonyException` ("Patching exception in method ..."), with these messages: a
  missing target `ArgumentException` "Undefined target method for patch method ...", a missing injected parameter `Exception` "Parameter
  "<name>" not found in <method>", a missing `___field` `ArgumentException` "No field <name> found on <type>". The rule matches that text, so a
  Harmony update that rewords it needs the rule checked. A throwing `Prepare`, `TargetMethod` or transpiler is wrapped the same way but comes
  from the mod (a `TargetInvocationException` over the mod's fault) and keeps its own notice; so does a parameter of a changed type ("The
  boxed value cannot have the requested type").
- The manifest's `apiVersion` must lie in `ModApi.MinimumVersion` (1) to `ModApi.Version` (11); otherwise the mod is refused at load with a
  message. 2 added `version`, `dependencies`, `loadAfter`, `incompatible`, `gameVersion`, `ModContext.Dependency<T>` and
  `IModDependents`. 3 added the chooser surface ("Chooser goals and jobs", `World.GiveOrder`) and removed `CharacterCold.Engaged`,
  `AiMind.Engine` / `EngineGoals` and `HoldPlatoon`'s in-world hold, so a mod on that surface declares 3 and an older game refuses it at load.
  4 added the [carrier](#carriers) hooks and the mods' [moving meshes](#moving-meshes), [sounds](#generated-sounds), [world
  objects](#world-objects), [windows](#mod-windows) and [console commands](#console-commands). 5 added the [terrain
  patches](#terrain-patches). 6 added the [map patches](#map-patches). 7 added the native HUD's `ModContext.MeitouUi`
  ([meitou-ui-modding](meitou-ui-modding.md)). 8 added [container sections](#container-sections), [item slots](#item-slots) in mod windows, [item
  picker categories](#item-picker-categories) and the production holds (`IProductionHold`). 9 added [networked commands](#networked-commands) and
  [networked snapshot extras](#networked-snapshot-extras). 10 added a mod's [shots](#shots) (`ModShot`, the `Gun*` rules, `ModGun`),
  `ModMeshes.DrawTurret` and the [container sections](#container-sections)' rule asked about a main grid. 11 added
  [server-only plugins](#server-only-plugins) (`"serverOnly": true`, `--plugins-dir`), `ICharacterSpawnObserver`, and `WeaponGrades`.
  An API 1 or 2 mod loads unchanged; one that uses a removed member gets the notice above. `gameVersion` ties a mod to the engine releases it was built against. The
  [data phase](#data-phase) (`IModDataPhase`) adds no manifest key; a mod using it names the releases that have it in `gameVersion`.
- Harmony patches non-public members; compiling against them takes the [reference package](#reference-package)'s publicized set, or a
  publicizer package (BepInEx.AssemblyPublicizer.MSBuild with `Publicize="true"`) on a release folder's assemblies. Compatibility is per game
  version ([Why this shape](#why-this-shape)): public names change too, as after v0.17.1, and internals change without notice.

### API compatibility

- A public method or constructor that gains a parameter keeps its old signature as an overload forwarding to the new one. C# fills a default
  in at the call site, so a mod's source still compiles against the new one while its built DLL asks for the old signature and throws
  `MissingMethodException`. The old copy drops any defaults it had (both carrying them makes a short call ambiguous, CS0121); a positional
  record keeps its old constructor and `Deconstruct`. A member whose old form cannot be forwarded (a changed type, a removed behaviour) is
  removed on purpose.
- The build checks the public surface of the four assemblies in the [reference package](#reference-package) (`Directory.Build.props`,
  `Directory.Build.targets`): ApiCompat (`Microsoft.DotNet.ApiCompat.Task`) compares each against its reference assembly in the
  `Meitou.References` of the release `MeitouApiBaseline` names, downloaded at restore, and fails on a public type or member that is gone. A
  removal meant to stay is listed in that project's `CompatibilitySuppressions.xml`: `dotnet build -p:ApiCompatGenerateSuppressionFile=true`
  rewrites the files, whose diff is the review; delete their `<Left>`/`<Right>` lines (the builder's paths), so an entry matches every
  configuration and framework. **Verified** (2026-11-26, the `Meitou.References` 0.23.0 package against master): a member
  replaced by a version with an added optional parameter (`Inventory.HasRoomFor(ItemInstance)`) is reported as removed (CP0002).
- `MeitouApiBaseline` is the last full release: `release.yml` refuses a release while it names an older one. Raise it once a release's
  package is on nuget.org and regenerate the suppression files.

### Retiring a hook

Where two hooks should be one, widen one and keep the other working as a redirect onto it:

- **One path.** The old hook is a thin adapter, with no logic or list of its own.
- **Same behaviour.** It gets the same values at the same moment, on the same thread, with the same power to change the answer. Where the wider
  hook covers more cases, the old one still fires only where it did.
- **Same order.** Mods on both hooks share one load order, so moving to the new hook never changes who goes first. A mod on both is called once
  per event.
- **Marked.** The old member is `[Obsolete]`, its message naming the replacement, the release that brought it and the date the old one may go. A
  date, because releases come too quickly for a version alone to give fair notice. An author who builds against the new release gets it as a
  compiler warning.
- **Logged.** When a mod has loaded, the game writes one line to its log for each `[Obsolete]` type or member the mod's assemblies, and its own
  libraries they refer to, name, override or implement, with that message (`ModOldApi`): `mod <id>: uses <member>, which is old and may be
  removed. <message>`. It reads metadata only: nothing runs during play, and a session without code mods reads nothing. It does not see a
  constant (the compiler copies its value into the mod) or a name given as text, to reflection or Harmony.
- **Listed.** The table below names it, with what to use instead and its date.
- **Removal.** Nothing goes before its date, or while a known published mod uses it. A redirect that costs nothing may stay.

A redirect that cannot reproduce the old behaviour exactly is a breaking change: say so in the pull request and the changelog. A Harmony patch on
a method the game stops calling does nothing and reports no error, so search known published mods for patches before moving logic out of a method,
and name the move in the changelog.

| Old | Use instead | May go |
|---|---|---|
| `BodyPartTemplate.PanelOrder` | `BodyPartTemplate.PartOrder` | no date |
| `CharacterCold.BedCommitUntil` | `ImplicitCommitUntil` with `Running` | no date |
| `FixtureRegistry.CanUseGathered` | `CanUse` | no date |
| `InventoryCommands.SiteGridRefusal` | `SlotRefusal` with the receiving section | no date |
| `PlayerSeat.HighlightRadius` | `HighlightReach` | no date |

## Platforms

- Managed DLLs run unchanged on the Windows, Linux and macOS builds.
- **Observed** (Harmony 3.0 RC notes): native async methods cannot be patched. The game runs on .NET 11, so this applies to any
  method compiled as runtime-async.
- **Observed** (2026-11-18, scratch app, win-x64, .NET 11.0.0, Lib.Harmony 3.0.0-rc.7): patching a generic method instantiation
  (`Method<int>`) throws `NotSupportedException`.

## Evidence

**Observed** (2026-11-04, win-x64, a scratch mod and harness against the release build, outside the repo, run as the game runs: tiered
compilation and PGO off, server GC): only allowed mods with a valid
manifest load and each refusal gives its notice; the process holds one `0Harmony` and one `Meitou.Modding` though the mod folder had its
own `0Harmony.dll`; a prefix applies, and a throwing `Initialize` loses its patch and registrations; a mod system's state survives
capture and restore; sidecars survive `SaveGame.Write`/`Load` and `Clone`; spliced systems land at their anchors and the standard list is
unchanged. The dialogue hooks are built but not exercised. **Verified** by `ModdingTests`: game assemblies resolve from the game, anchors,
sidecar round trip, and a hashed mod system agreeing at 1 and 4 threads.
