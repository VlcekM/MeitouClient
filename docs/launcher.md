# Launcher

`launcher/Meitou.Launcher` (Avalonia, `meitou-launcher`): installs game releases from GitHub, edits the mod list like Kenshi's own
launcher, keeps mod presets and starts the game. Styled after the Meitou UI kit ([meitou-ui](meitou-ui.md)) with its own title bar; Exo 2
(`KenshiFonts`) and the rust, parchment, forged button, tickbox and katana textures from `Kenshi_UI.png` (`MeitouSkin`, `NineSliceSurface`)
are read from the Kenshi install at runtime (falling back to token gradients without an install), nothing is shipped. Mods come only from disk (`mods/` and downloaded workshop
items). The launcher never downloads or hosts mods. Settings → Multiplayer mod cache → Clear cache removes the game's
[session downloads](replication.md#mod-parity) after confirmation while the game is closed.

Tooltips open beside the pointer, never under it (`ToolTipPlacement.cs`): below the cursor, else above it with a 4 px gap. **Observed**
(Avalonia 12.1.4 `ManagedPopupPositioner`, decompiled): a flip keeps the popup's offset, so the stock pointer placement (offset 20 px down)
flipped above the pointer near the screen's bottom covered the cursor and took the next click; the gaps are part of the anchor box instead.

## Releases

- One repository, two tag families: the game `v<version>` (`release.yml`, nightlies `nightly.yml`), the launcher `launcher-v<version>`
  (`launcher-release.yml`, changelog `launcher/CHANGELOG.md`). A full launcher release is marked Latest and game releases never
  are, so `/releases/latest` (README's link) is the newest launcher; README's
  setup links are `/releases/latest/download/<name>`, so the Setup/AppImage/pkg names must stay free of the version. Full releases of both pass
  `--notes-start-tag` with the previous tag of their own family, so the generated notes never span the other family's tag.
- Both manual release workflows accept `build_only`: packages go to workflow artifacts, with no tag, release or announcement;
  the supplied version needs no changelog section. Mac matrices include standard .NET 11 and separate .NET 10
  [legacy compatibility](macos-port.md#running) builds for both architectures.
- The manual game release runs Linux quick tests and Windows and macOS replay checks by default. `skip_tests` skips those checks
  for that run only. Version and changelog checks still apply.
- Windows packaging (including build-only and nightly runs) requires a clean Defender scan of the downloads and unpacked archives
  before upload (`scan-windows-release.ps1`). The independent reference package has the same check. Skipping game tests never skips scanning.
- Before publishing, the release jobs create GitHub build provenance for the launcher assets, game zips and pre-upload reference package.
  Verify the build origin of a GitHub release download with `gh attestation verify <file> --repo VlcekM/MeitouClient`.
- Both tag the commit the run started on with `GITHUB_TOKEN`. **Verified** (throwaway test workflow, 2026-10-22): GitHub refuses that
  token a tag or release (HTTP 403 "Resource not accessible by integration") on a commit whose `.github/workflows/` files differ from
  the current master, as it lacks the `workflows` permission. So pushing a workflow edit while a release runs fails its release step;
  re-run it from a new dispatch, or publish the run's artifacts by hand with `gh release create` (launcher 1.1.1 was).
- Nightlies: `nightly.yml` runs once a day (17:00 UTC "daily", or by hand) and publishes
  `v<X.Y.Z+1>-nightly.<yyyymmdd>`, a second build on the same UTC day `….<yyyymmdd>.2`
  (patch after the newest full release) as a pre-release without a changelog section; its notes list every
  commit since the newest game tag (GitHub's generated notes cover only merged pull requests, so nightlies don't use them). It is skipped when nothing
  outside `news/`, `site/`, `launcher/`, `docs/` and `.github/workflows/` changed since the newest game tag (nightly or full). Only the newest 14
  nightlies are kept, so the releases page and the launcher's Versions list stay short. Each nightly's commit list, and each full or launcher release's changelog section, is posted to Discord
  as the Tinfist bot (secret `DISCORD_BOT_TOKEN`, repository variable `DISCORD_NIGHTLY_CHANNEL`), else through the `DISCORD_WEBHOOK_URL`
  channel webhook, when set. The launcher shows them with the Nightly builds checkbox beside Play ticked ("Play latest nightly"; ticking it asks first, with Yes under the pointer, warning of crashes and corrupted saves) (GitHub pre-releases; `IncludePrereleases` in `launcher.json`). Installed versions stay listed either way; an update is offered only for a release newer than the newest installed. An installed version GitHub does not list (a build made from source and copied into `versions/`, e.g. `99.0.0-dev`; `Releases.LocalReleases`) is a row at the top of the Versions list's All tab, selectable, uninstallable and openable like the others, and is the arrow menu's "Latest" while it is the newest. The Versions page's tabs All, Nightly (pre-releases) and Stable (full releases) filter the list (`VersionsTab` in `launcher.json`); the Nightly builds checkbox still decides whether nightlies not installed are listed. On All, the newest nightly and the newest full release with a build for this platform carry "Latest nightly" / "Latest stable" in the row's state, before "Installed" or "Installed - Play". Double-clicking a row of the Versions list installs it (not while a download runs), or selects it to play when installed.
- Uninstall older versions (opposite the Versions filters) keeps the newest installed version, even when a newer release is available.
  It confirms the versions to remove, ignores the list filter, and does not remove shared saves or settings. A download or running game blocks cleanup.
- Game assets: `Meitou-<version>-<rid>.zip`, `<rid>` as .NET's `RuntimeInformation.RuntimeIdentifier` (`win-x64`, `linux-x64`,
  `osx-x64`, `osx-arm64`). Legacy Mac assets append `-legacy` to the RID. The legacy launcher selects only those assets and uses
  matching Velopack channels (`osx-x64-legacy`, `osx-arm64-legacy`), so self-updates stay on .NET 10. An Intel launcher on Apple silicon
  (Rosetta) takes the ARM builds, of the game and of itself ([Renderer on macOS](#renderer-on-macos)). Its pack ID and app title are
  `MeitouLauncherLegacy` / `Meitou Launcher Legacy`; installed games live in `versions-legacy/`, separately from standard builds.
  Settings are shared; moving the installed versions to a new install folder moves both build families. A release with no matching zip is listed but not installable.
- The list comes from the REST API without a token (60 requests an hour per IP). Every page is read (`per_page=100`, until a short page),
  cached together with page 1's ETag in `releases-cache.json`; an unchanged page 1 is a 304 that costs no quota and keeps the cache. Downloads use the asset URLs, which don't count
  against the quota.
- A download is checked against the asset's `digest` (`sha256:<hex>`) when GitHub lists one. The zip's single top folder becomes
  `versions/<version>/`. The game is `MeitouClient[.exe]` since 0.15 (`meitou[.exe]` before); on macOS the launcher looks for
  `MeitouClient.app/Contents/MacOS/MeitouClient` first ([macos-port](macos-port.md#app-bundle)), so flat older builds still run
  (`Releases.GameExecutables`). The version's own files (`settings-schema.json`, `log.txt`) are read beside the executable it finds. On Unix
  the executable gets its execute bits. Cancelling a download removes the partial zip and unpacked folder.

## One executable (Native AOT)

- `dotnet publish -r <rid>` gives a single Native AOT `meitou-launcher[.exe]` (`PublishAot`, ~45 MB on win-x64, **Verified**
  2026-10-20) and nothing else: no symbols, no native libraries beside it. `Meitou.Core` is `IsAotCompatible`, so code it or the
  launcher adds that AOT can't compile (reflection `JsonSerializer`, for one) fails the build; JSON goes through `LauncherJson`.
- Avalonia's native libraries (`libSkiaSharp`, `libHarfBuzzSharp`, on Windows ANGLE's `av_libglesv2`, on macOS
  `libAvaloniaNative`) can't be linked in, so the publish embeds them as `native/<file>` resources. `NativeLibraries.Load` (right
  after Velopack's hooks) writes them once to `native/<16 hex>/` in the data folder (a SHA-256 of the per-file hashes the build stores as the
  `NativeLibraries` assembly metadata, so startup hashes no library), loads them by full path and
  points SkiaSharp's, HarfBuzzSharp's and Avalonia.Native's P/Invokes at them; ANGLE is then found by name as an already loaded
  module (Windows only: macOS dyld doesn't match a bare name to a loaded library, issue #16). Other `native/*` folders are deleted when not in use.
  Debug builds embed nothing and load them from beside the executable.
- Statically linked Skia/ANGLE (third-party prebuilt packages, win-x64 only) would avoid the extraction; not used, so all four
  RIDs share one mechanism on the official binaries.
- Building it locally needs the platform's native toolchain: the MSVC C++ build tools on Windows (with `vswhere.exe` on `PATH`),
  `clang` and `zlib1g-dev` on Linux, Xcode on macOS.

Settings → Interface scale adjusts the launcher from 75% to 150% of the desktop scale in 5% steps. Ctrl+0 resets it to 100%.

## Self-update (Velopack)

- `launcher-release.yml` packs the launcher with `vpk pack` (Velopack, MIT; `vpk` version = the `Velopack` package version) on each
  runtime's own OS, one channel per RID (`--channel <rid>`, packId `MeitouLauncher`): Windows `-Setup.exe` + `-Portable.zip`,
  Linux an AppImage, macOS a bundle and installer (Mac-only tooling, unsigned). Every file name carries its channel
  (**Verified** for win-x64: `MeitouLauncher-<v>-win-x64-full.nupkg`, `releases.win-x64.json`, `assets.win-x64.json`,
  `RELEASES-win-x64`), so all four go on one `launcher-v<version>` release; the job fails on a name clash.
- `Program.Main` calls `VelopackApp.Build().Run()` first. `LauncherUpdater` uses `ExplicitChannel = <rid>` and a `GithubSource`
  whose `GetReleases` returns only the newest `launcher-v*` release with this channel's feed (`releases.<channel>.json`), from the
  launcher's own cached list. Velopack's stock listing reads just
  the newest 10 releases (`per_page=10`, page 1; **Verified** in its source 2026-10-19), which game releases would crowd out;
  its `GitBase` downloads and merges the feed of every release given, one after another (one failed download fails the check), and
  skips releases without one. Only full packages are published; a delta chain would need the feeds between two versions too.
- Checked each time the release list loads, or manually from Settings ("Check for updates"). Installed by Setup or AppImage (`UpdateManager.IsInstalled`): at startup the launcher
  downloads and applies a newer version and restarts into it (Settings toggle, `AutoUpdateLauncher`, default on); when off or failed, the title bar and Settings offer "Update launcher to
  <v>" / "Update to <v>" to retry. Launchers up to 1.0.4 only offer the buttons. Run from anywhere else (a build, a copied folder):
  the same buttons open the newest `launcher-v*` release page.
- **Unknown**: the update path end to end (1.0.1 → 1.0.2 is the first real one).

## App menu (Linux)

- Run from the AppImage (`APPIMAGE` is set, by the AppImage runtime), the first-start dialog offers "Add to the app menu" (ticked) and
  Settings has an Add/Remove button. `AppMenuEntry` writes `wiki.kenshi.meitou.launcher.desktop` and a 128 px `.png` to
  `$XDG_DATA_HOME/applications` (`~/.local/share/applications`), with `Exec` and `TryExec` set to the AppImage, so the menu hides the entry
  once the AppImage is deleted. While the entry exists, each start rewrites it for the AppImage's current path.
- The window's X11 class is `MeitouLauncher` (`X11PlatformOptions.WmClass`; Avalonia's default is the executable name), Velopack's packId
  and the `StartupWMClass` of both this entry and the AppImage's embedded one. **Verified** with `xprop` in a headless gamescope:
  `WM_CLASS = "meitou-launcher", "MeitouLauncher"`.
- The AppImage's file icon is its 64 px `.DirIcon`; Dolphin shows it only through KDE's AppImage thumbnailer, which needs `libappimage`
  (an optional dependency of `kio-extras`). **Observed** on CachyOS: without it `ldd` reports `libappimage.so.1.0` not found for
  `appimagethumbnail.so`, and Dolphin shows the generic icon.

## Unsigned macOS packages

The macOS launcher and game are **not notarized**: there is no paid Apple Developer ID in this project. The app and the
published executable are ad-hoc signed where the build produces them, but Gatekeeper will still warn, and a `.pkg` downloaded
through a browser may be blocked outright.

- Tell users to right-click the downloaded `.pkg`/app and choose **Open**, then allow it in **System Settings → Privacy &
  Security** if macOS still asks. Do not tell them to disable Gatekeeper globally.
- Prefer a `.dmg`/zip with the `.app` when the `.pkg` is hard to open; test the exact path on a clean macOS account.
- Publish SHA-256 checksums beside the release; the source is public, so the warning is at least understandable.
- Test the launcher's self-update path while unsigned; if macOS blocks it, a manual update is the fallback.
- If the project ever gets a Developer ID, notarize the launcher and game binaries; no code change should be needed.

## Unsigned Windows binaries

No Windows exe or DLL we ship has an Authenticode signature (ours and NuGet ones like `DotRecast.*`, `BepuPhysics`).
**Observed** (issue #127): Smart App Control refused `DotRecast.Recast.dll` (`FileLoadException`, `0x800711C7`) on one Windows 11
machine while other unsigned files loaded; its verdict is per-file cloud reputation, so any of them can be the one refused. The game
then shows a message box (`GameConsole.ExplainBlocked`) saying to turn Smart App Control off, and closes. Code signing every Windows
binary in `package-release.ps1` is the real fix (not set up).

## Windows without the Visual C++ runtime

A fresh Windows has no Visual C++ 2015-2022 runtime (`VCRUNTIME140.dll`, `VCRUNTIME140_1.dll`, `MSVCP140.dll`), which some native libraries we
ship import: `soft_oal.dll` (sound, launcher and game), `glfw3.dll` (the window) and `freetype.dll` (fonts). The launcher opens without it, its
news videos silent (`NativeLibraries.Load`, #4657). The game cannot open a window, so it says what to install in a message box
(`GameConsole.ExplainMissingRuntime`) and closes.

## Launcher errors

The launcher has no console, so an error nothing catches would close it without a word, above all one before its window opens (its native
libraries refused or not writable). `StartFailure` writes the error to `launcher-error.txt` in the launcher's home folder and shows it in a
message box on Windows, in the launcher's language. For a file Smart App Control refused the box says how to turn that off, as the game's does. It is
told by the error's code (`0x800711C7`) or by Windows' own message for it: the released launcher is Native AOT, whose runtime gives a refused native
library only that message.

## Game zips per runtime

`release.yml` and `nightly.yml` run `tools/scripts/package-release.ps1 -Rid <rid>` on one runner per RID (win-x64 on Windows, linux-x64 on Ubuntu,
both osx RIDs on macOS) and attaches all four zips to the one `v<version>` release. Each zip has a single top folder
`Meitou-<version>-<rid>/` with the game (named by `Meitou.Game`'s `AssemblyName`), `meitou-viewer` and the self-contained .NET runtime; macOS zips hold
them in `MeitouClient.app/Contents/MacOS`, the readme and licences beside the bundle. Unix zips are made with
`zip(1)` (execute bits kept), macOS binaries (and Apple Silicon dylibs; Intel ones stay as shipped, as re-signing corrupts the unpadded shaderc and spirv-cross) are
ad-hoc signed, runtime debug symbols (`*.dbg`, ~250 MB) are dropped.

Native dependencies off Windows:
- Bundled from NuGet runtimes (**Verified** in the linux-x64 publish output): `libopenal.so`/`.dylib` (OpenAL Soft 1.23.1),
  `libglfw.so.3`/`.3.dylib` (GLFW 3.4), `libshaderc_shared`.
  On Linux the bundled GLFW is loaded before a system one (`NativeLibraryPaths`): Fedora builds its own with assertions on, and that build
  aborts the game at a mouse button past `GLFW_MOUSE_BUTTON_LAST` (`_glfwInputMouseClick`), which the bundled build ignores.
  The bundled one opens a native Wayland window in a Wayland session, where a distribution's X11 build of GLFW 3.3 gave an XWayland one (below, the Steam overlay).
- Only in the win-x64 zip: DLSS/Streamline 2.14.16 (`sl.*.dll`, `nvngx_dlss.dll`, `nvngx_dlssg.dll`, `NvLowLatencyVk.dll`) and FSR 3/4 (SDK 1.1.4 `amd_fidelityfx_vk.dll` and SDK 2.4.0 loader, upscaler and frame-generation DLLs),
  copied from vendor SDKs by `package-release.ps1`; both load via `NativeLibrary.TryLoad` and report a reason when missing. `FfxApi` also loads the Vulkan loader by name (`vulkan-1.dll`, `libvulkan.1.dylib` on macOS).
- Only in the linux-x64 zip: the DLSS model `libnvidia-ngx-dlss.so.310.9.16` (NVIDIA DLSS SDK 310.9.16, `lib/Linux_x86_64/rel`) and NGX's
  client library `libmeitou_ngx.so` (the SDK's static `libnvsdk_ngx.a`, linked by `tools/scripts/build-ngx-shim.sh`), with NVIDIA's licence,
  added by `package-release.ps1`; NGX's core comes with the NVIDIA driver.
- Linux also bundles the patched SDK 1.1.4 FSR 3 library (`tools/scripts/build-ffx-linux.sh`). It has no FSR 4 library: AMD ships none for
  Linux, so the player supplies it ([FSR 4](render-post.md#fsr-4)).
- Linux: the Vulkan loader (`libvulkan.so.1`) and driver come from the system, as do X11/Wayland and the OpenAL backend
  (PipeWire/PulseAudio/ALSA). **Verified** (KDE on Wayland and X11, RTX 3070 Laptop with the NVIDIA driver, GLFW 3.4): the game starts, loads a large save, renders and plays with sound; other distributions, AMD and Intel GPUs were not run. Case-sensitive file systems need `GameFiles.Resolve` for paths from game data.
- macOS: no Vulkan loader or MoltenVK is bundled (no `Silk.NET.MoltenVK.Native` reference); the user installs them
  (Homebrew or the LunarG SDK). Runs on Apple Silicon, see [macos-port](macos-port.md). Browser downloads get
  Gatekeeper's quarantine flag (no Apple signing or notarisation).
- Kenshi's Steam folder is found on Windows and Linux (native, `~/.steam/steam` and Flatpak Steam; `GameInstall`); on macOS it comes
  from `KENSHI_PATH` or the console prompt.

## Files

The launcher's home folder (its program, once installed, is Velopack's, e.g. `%LocalAppData%/MeitouLauncher`) is `%LocalAppData%/Meitou`,
`~/.local/share/Meitou` or `~/Library/Application Support/Meitou`. It always holds `launcher.json` (Kenshi folder, install folder, channel, chosen
version, launch arguments, Metal memory budget, presets, language, `ModDetailsShown`, `VersionsTab`, the window's normal size and whether it was
maximised or full screen, restored within the primary screen) and the launcher's `native/` and `vulkan/` libraries.

### Data folder

Meitou's data folder (`LauncherConfig.DataDirectory`) is the install folder (below), the home folder by default. It holds the game's
`meitou.user.json`, look presets and tutorial state, its saves (`save/`), photo presets, camera shots, NGX folder and every derived-data cache
(shaders, `pipeline-cache.bin`, LODs, impostors, terrain, foliage, navmesh, icons), and the launcher's news, release and benchmark files. The
game resolves `meitou.user.json`, look presets and `__tutorials.data` directly through `DataFolder` (`MEITOU_DATA_DIR`, default the home folder;
an existing file in the working directory or next to the executable is migrated there on first run), so every version and direct launches outside
the launcher share them. The launcher still runs the game from that folder and passes it in `MEITOU_DATA_DIR` (`DataFolder`, Meitou.Core); an
unset variable, or one that is not a fully qualified path (a Linux path under Proton), means the home folder. Versions from before the variable
keep their saves and caches in the home folder. `--cache-root` and the `MEITOU_*_CACHE` variables still override the caches' place. The game
gets the Kenshi folder through `KENSHI_PATH`. On macOS, **Vulkan** gets `DYLD_LIBRARY_PATH` pointing at the
launcher's `vulkan/` folder (both names for the Vulkan loader and a link to MoltenVK) plus the MoltenVK setting
([macos-port](macos-port.md#running)). When the loader or MoltenVK is not installed, Play opens a dialog with Homebrew's command to copy, and a
benchmark stops with the same text (`MacSupport.VulkanMissing`). Keeping the loader in its own folder avoids putting all of Homebrew's
`libjpeg`/`libpng` on the game's dyld path. **Metal** gets neither.
Play refuses while the game it started still runs. A game that exits with a non-zero code is reported in the status line, with its
`log.txt` path when that run wrote one. On Windows, exit code -2146233082 (`COR_E_EXECUTIONENGINE`) without a log is .NET refusing to start:
an executable marked for hardware-enforced stack protection (CET) needs certain Windows updates on a processor that has it
(`Thread::StaticInitialize` in .NET's `threads.cpp`; .NET writes the reason only to a console). A build with `CETCompat` off
(`Directory.Build.props`) is not marked and starts there; 0.53.0 and older are marked. For a marked version a dialog says to install a newer
one or update Windows, and a benchmark stops with the same text (`GameExit`).

### Renderer on macOS

The Mac decides, not the player (`MacSupport.Renderer`): Metal on Apple silicon, Vulkan through MoltenVK on an Intel Mac. `--renderer` in
**Launch arguments** overrides it, for Play and for the settings the Graphics page shows. A release whose `settings-schema.json` does not list
Metal in `renderers` (before 0.15.1) runs on Vulkan. The launcher runs installed GitHub releases, not local checkouts.

- The renderer choice launchers up to 1.32 kept in `launcher.json` is dropped when it is read, with any `--renderer` in Launch arguments, which
  it had overridden (`LauncherConfig.DropRendererChoice`).
- An Intel launcher on Apple silicon (`MacSupport.AppleSilicon`; .NET's `OSArchitecture` is Arm64 under Rosetta too, **Verified** in its 10.0 and
  11.0 sources) installs and starts ARM games, and its next update is the ARM build, even of the version it already has
  (`AllowVersionDowngrade`; **Verified** with Velopack 1.2.161's update check on a made-up feed). An Intel game installed there
  (`MacSupport.IsIntelProgram`, its Mach-O header) does not count as installed: its version is offered again and the ARM build replaces it.
  While any are left, in `versions/` or among the benchmark's builds, the ARM launcher asks at each start, unless a game runs, whether to
  remove them (`OfferIntelRemovalAsync`); the answer is not kept.

On Apple silicon, Settings also has a **Metal memory budget**: Auto (default), Safe 5120 MB, Balanced 6144 MB and, on 16 GB-or-larger
Macs, High 8120 MB. Auto passes nothing and the game sizes the ceiling to the Mac's memory (a third of it, 5120 to 10240 MB: 5376 on 16 GB,
8192 on 24 GB). It is the game's soft `VramGuard` ceiling, not a hard VRAM reservation; Apple silicon uses unified memory
shared with macOS and other apps. The launcher passes a chosen size as `MEITOU_METAL_GPU_BUDGET_MB` only when it starts Metal. A
`launcher.json` that stored 5120 before Auto existed keeps it. The
GPU foliage cull is on by default in the game ([metal-gpu-cull-plan](metal-gpu-cull-plan.md)); `MEITOU_METAL_GPU_CULL=0` is a
diagnostic the launcher passes through.

### Kenshi data

Meitou ships no Kenshi assets. The first-start dialog explains that Kenshi is required and links to
[kenshi-on-macos](kenshi-on-macos.md), which covers copying a Windows install, CrossOver/Whisky, GOG/Wine and the advanced
DepotDownloader route. The launcher's **Find** searches macOS Steam, CrossOver and Whisky locations, and **Browse** accepts any
folder containing `data/gamedata.base`. DepotDownloader is not bundled or automated: it needs Steam credentials and ownership.

## Steam overlay and play time

- In a Debug launcher run, Play uses `src/Meitou.Game/bin/Debug/net11.0/MeitouClient.exe` when available, so source changes are tested instead of an older downloaded release; Release builds continue using the selected installed version. Debug runs redirect the child's stdout/stderr into the launcher's console and debugger output.
- Settings → **Launch as Kenshi on Steam** (Windows, Linux and macOS, `LaunchAsSteamKenshi`, on by default; also asked in the first-start dialog) gates this. Off, Play sets no app ID, removes inherited `SteamAppId`/`SteamGameId` and a leftover `steam_appid.txt` holding `233860`, so the game skips Steamworks (no overlay or play time).
- On, for Kenshi installs that include `steam_api64.dll` (the Steam copy; on Linux too, as Steam installs the Windows build), Play writes `steam_appid.txt` (`233860`) in the working directory and beside the Meitou executable (not on macOS: it is inside the app bundle) and sets `SteamAppId`/`SteamGameId` for the game, then removes the files when Meitou exits (or on the next Play, if the launcher closed first). If either place already holds another ID, it writes nothing and sets no variables. The game (not for `--screenshot` or a start listing) loads the Steam API library (`SteamApiLibrary`: the install's `steam_api64.dll` on Windows, [below](#linux-steam-api-library) on Linux) and calls `SteamAPI_InitFlat` when exported, else `SteamAPI_Init`, before creating its graphics device, and `SteamAPI_Shutdown` on exit. macOS, and a missing library, skip it with a `Steamworks: skipped (...)` log line; on macOS the App ID serves only the connection to the Steam client (lobbies, below), so no overlay or screenshot key.
- **Unknown** (from the [Steamworks API](https://partner.steamgames.com/doc/sdk/api) and [overlay](https://partner.steamgames.com/doc/features/overlay) docs, not yet checked against a Steam run): a direct launch with `steam_appid.txt` counts as Kenshi play time, needs a Kenshi licence and a running Steam client, and gets the overlay on Vulkan, whose FPS counter is under Steam Settings → In Game.
- On Linux, while the Steam client runs (`~/.steam/steam.pid` names a live `steam` process; without it the renderer's input queue fills up and
  mouse movement stalls, #4441), Play also adds the overlay renderer, `~/.steam/bin64/gameoverlayrenderer.so`, to the game's `LD_PRELOAD` (`SteamOverlay`), because Steam
  preloads it only into a game that Steam starts. Steam keeps `bin64` linked to the folder of the client that runs. An inherited preload stays, and a
  renderer that Steam already preloaded is not added again. **Observed** (X11, native Steam client, Meitou 0.46.2, RADV): with the renderer the overlay
  opens, also without `libsteam_api.so`; without it, or with the older renderer in `ubuntu12_64`, nothing shows.

- Multiplayer through the Steam client (lobbies, Rich Presence, Join Game, `meitou://` links) is [replication](replication.md#steam); it needs the same App ID.

### Linux Steam API library

Kenshi ships only the Windows `steam_api64.dll`, so on Linux the game loads `libsteam_api.so` from the Steamworks SDK
(`redistributable_bin/linux64/`, a free download from [Steamworks](https://partner.steamgames.com/downloads/list) after accepting the SDK
Access Agreement). The first place that has it wins:

1. Beside the `MeitouClient` executable, where a release can bundle it.
2. `MEITOU_STEAM_API_PATH`: the file or its folder.
3. `steam-runtime/` in the working directory (git-ignored in the repository).

- **Observed** (KDE Plasma on Wayland, native Steam client, SDK 1.65 library): the log says `Steamworks: initialized for Kenshi (233860)`,
  Steam's log has `Adding process … for gameID 233860` at start and `Removing process …` at exit, and Kenshi's play time grows. Started
  outside the launcher, the game needs `SteamAppId=233860` (or `steam_appid.txt`) and a running Steam client.
- To start Meitou from Steam's Play button, set Kenshi's Launch Options to `bash -c 'exec /path/to/MeitouClient' %command%` (or a script
  that sets the variables above and starts it). **Observed** to track play time the same way.
- **Observed**: the Steam overlay (Shift+Tab) draws only on an X11 window. On a Wayland session GLFW opens a native Wayland window (it reads
  `WAYLAND_DISPLAY` and `XDG_SESSION_TYPE`), where the overlay's layer loads but nothing shows. Starting the game with
  `env -u WAYLAND_DISPLAY XDG_SESSION_TYPE=x11` gives an XWayland window and the overlay, but no HDR: the X11 swapchain is
  `B8G8R8A8Unorm`, and KWin's HDR layer adds HDR colour spaces to native Wayland surfaces only.
- **Observed** (gamescope 3.17, KDE with HDR on): overlay and HDR together inside gamescope, as
  `gamescope --hdr-enabled --hdr-debug-force-output -f -- env -u WAYLAND_DISPLAY XDG_SESSION_TYPE=x11 ENABLE_GAMESCOPE_WSI=1 /path/to/MeitouClient`
  (the swapchain is `A2B10G10R10UnormPack32` HDR10). Without `--hdr-debug-force-output` gamescope does not see the desktop's HDR and the
  game stays SDR.

The version folders, `downloads/` and the [data folder](#data-folder) live in the install folder, by default the home folder. On first start
(until `FoldersConfirmed` is saved) an overlay asks for the install folder and the Kenshi folder, prefilled with the current and
the detected ones. Changing the install folder there moves the data and the installed versions (copied, then deleted, across drives). In
Settings (refused during a download or while the game runs), when the old folders hold data or versions, a question offers **Keep them**,
**Move, delete caches (size)** (shown when there are caches; the game builds them again) and **Move them**. Kept, they stay in the old
folder, the new one starts with only what it holds and the list shows only its versions as installed; Escape cancels the change. A move
takes settings and saves first (a failure there keeps the old folder), then the versions, then the caches (`DataMove`); a failure in those
still switches and the status names what stayed behind. A folder already in the target gets what it lacks, a file already there wins, links
are made again rather than followed (`FolderMove`; the benchmark's Proton prefix links to `/`), and an entry holding the new folder stays.
From the home folder everything but `launcher.json`, `native/` and `vulkan/` moves; from a chosen folder (perhaps a shared one) only the
names Meitou writes.

A `launcher.json` with an install folder from before the data followed it (`DataInInstallFolder` unset) keeps the data in the home folder
until the player answers the same question at a start (**Later** asks again next start); with nothing in the home folder the install folder
is used at once.

## Graphics

The Graphics page (`GraphicsPage.cs`, `GameSettings.cs`) shows the settings the version Play starts lists in its
`settings-schema.json` (`SettingsSchema`, Meitou.Core) and edits the data folder's `meitou.user.json` as a JSON tree, keeping every
key it does not show. The game writes the schema (`--settings-schema <file>`, `LauncherSchema.cs`; `package-release.ps1` runs it
for every zip) from the names it saves under: top-level `UserConfig` properties in camelCase (`fullScreen`, `vSync`, `fpsLimit`) and
every Tab panel slider and switch under `graphics` (a slider by label, `WorldFrame.*Slider`; a switch as `Meitou: <label>`, 1 on,
0 off: the Faithful / Meitou switches and `WorldFrame.*Switch`), with names and hints from the in-game menu. So a renamed or new
setting reaches the launcher with its release; the launcher knows none of them. The schema also names the release (`gameVersion`, its tag) and
the code-mod API range it loads (`codeModApi`), which the Mods page judges that release's code mods by, whatever the schema's `format`
([modding-dependencies](modding-dependencies.md#launcher)). A version without a schema (older), or with a newer `format`, gets no page.
Rows a computer lacks (tessellation, the Meitou shadows' filter) are listed anyway; the game ignores their keys.

- The schema is also the catalogue the game's own Display and Graphics pages are drawn from ([native-ui](native-ui.md)), so the launcher's
  rows and the game's are the same: names, ranges, value text, choices, impact (`impact`, beside the name) and order.
- Each schema section is a tab: Display (with `tickAhead`, the world tick alongside drawing), then the game's Graphics sub-pages (Lighting, Water & reflections, Terrain, Vegetation, Objects, Characters, Sky & weather, Colour, Post FX, Interface; the tabs' names cut at the "&")
  as `SettingsMenu.Section` / `ToggleSection` place them, switches first. Interior lamps is not listed: it changes the stealth sight, so it
  is on the game's Advanced page only, as is Lamp warmth.
- Mutually exclusive techniques are one choice each (`WorldFrame.ChoiceSliders`): `Sun shadows` (Off / Faithful cascades / Meitou cascades /
  Traced), `Ambient occlusion type` (Off / SSAO / GTAO), `Global illumination` (Off / Probes / Probes + hybrid).
  The switches they stand for (`WorldFrame.ChoiceDrivenSwitches`) are not listed but stay saved; the game (Vulkan and Metal) applies a saved choice after
  them at start, so the launcher's choice wins and an older file of switches alone keeps its look.
- A section's `groups` (null in older schemas: flat rows) are the menu's features (`FeatureGrouping.FeatureGroups`): one row headed by
  a setting (`header`) or a `title` and `description`, with an arrow folding its `members` under it (closed until opened; open ones stay
  open while the launcher runs), named without the feature's name they repeat, as in the game. The Display section has two: the upscaler (render scale and its custom value, sharpness, DLSS preset, FSR version) and HDR output (white and peak brightness).
- The page pins a single-row **Faithful | Meitou** mode toggle, per-mode **Preset** picker (with a live `{1} modified` pill, direct **Revert**
  button when tweaked, and a **Manage** menu for saving, sharing, importing and deleting custom presets), **Quality** / **Detect**, and
  **Search settings** above underlined section tabs (with brass dots on tabs holding modified settings) and a recessed scrollable well of
  compact rounded setting cards (warmer for foldable features, with colour-coded performance impact pills). On **Faithful**, only base-game
  settings, allowed technique choices (capped by `looks.faithfulCaps`), and Faithful presets are shown, hiding Meitou-only effects and empty
  tabs; on **Meitou**, all settings, tabs and Meitou presets are shown. Searching filters across every visible tab and auto-expands matching
  feature groups. Collapse all, Expand all and two-click Reset graphics sit in the header.
- The look's list and buttons: the look (Faithful, `looks.presets`, then the player's files, then the enabled
  mods' `presets/*.json`, marked with the mod's name and not saved over or deleted; a Faithful preset marked so, choosing it turns
  Faithful on), the changes from it
  (`looks.keys`, the look tabs' settings: Revert; Save for the player's own), Save as (a name), Share (an `MT1:` code on the clipboard),
  Paste, Delete (two clicks). Files and codes are the game's (`LookPresetFile`, Meitou.Core); a saved preset holds what differs from
  `looks.meitou` and, on Faithful (`look`: `faithful`), from `looks.faithful` with the technique choices above `looks.faithfulCaps`, marked `looks.made`; Share
  copies the look as it is now. A preset's `mods` values ([modding](modding.md), "Look presets") are written to `modSettings` when
  it is chosen, those the look before held and it does not removed (the mod's default); they go with the preset when it is saved or
  shared. The launcher shows no mod setting and knows none but those a preset holds: one changed in the game stays as it is, and the game
  counts it as a change from the preset (`LookChoices`). **Observed** (2026-11-27, Windows, the Debug launcher on a 0.22.2 nightly's
  schema, a preset file put in an enabled mod's folder): the picker listed Meitou, the schema's two examples, the player's preset and the
  mod's; choosing the mod's showed the mod's name beside it with no Save or Delete, and wrote `lookPreset`, its `values` and its `mods`
  values under `modSettings`; choosing Meitou took `lookPreset` and those mod values out again.
- `looks` (null in older schemas: no row) is the Look row: Faithful (`faithfulLook` true) or Meitou, either with a look preset
  (`lookPreset`: one of `looks.presets`, the first saved as no key, or a player's JSON file in `looks.folder` beside `meitou.user.json`, its
  `name`, `look` and `values`; under plain Faithful it keeps a Meitou preset's name for the Meitou button). A look is a set of `graphics`
  values, as the game's menu applies it: `looks.faithful` (every Faithful / Meitou effect switch off but the performance ones, the look
  sliders at the game's value) or `looks.meitou` with the preset's own values over them (the quality tier's switches are left to the tier);
  a Faithful preset's own values go over `looks.faithful`. Faithful also caps the technique choices at `looks.faithfulCaps`
  (`WorldFrame.FaithfulChoices`: sun shadows 1, the game's cascades; ambient occlusion type 0; global illumination 0; not those a Faithful
  preset sets), keeping one already below (shadows off stay off): the game reads a saved choice over the switches it stands for, so without the cap a
  saved indirect light stayed on under Faithful. Choosing one writes them, so the rows show it at once and the game counts no change from
  it; at Potato and Low the game still holds the tier's look switches off at start unless kept on (`QualityTiers.ApplySavedPreset`). No `faithfulLook`
  reads Faithful when every switch Faithful turns off and Meitou turns on is saved off, as the game does (unsaved, not written back). A look
  slider's Default writes the look's value. A value of a setting not in `looks.keys` (a tier's, a saving) is written only when the side changes.
  `looks.choices` (none in older schemas) lists the technique choices that stand for a look switch (ambient occlusion type, sun shadows): the
  choice's row is marked while it turns the `switch` the other way than the look, a preset holds the `switch`, and choosing the preset moves the
  choice to `off` or back to its start value. Which technique is on stays the quality preset's.
- `presets` (null in older schemas: no row) is the Quality list over the top-level `graphicsPreset`. The game saves the preset its
  settings sit at (Custom when none) and at start applies a saved one they do not sit at (not under `--low-end`, `--benchmark-baseline`, `--meitou` or `--faithful`), so a preset chosen in
  the launcher takes effect on the next start; choosing one (or Detect, or a look while a preset is set) also writes the preset's
  `values`, so the rows show them at once: `meitou` or `faithful` by the look's side, then each `when` value whose condition holds; under Meitou the
  switches only another preset sets (Potato and Low hold effects off) go back on, and those they hold off are no change of the look. A slider only the preset left behind sets
  (Potato's render scale) goes back to its start value unless it was moved since. `LauncherPresets`
  computes them from the tier tables. **Verified** (2026-12-23, each tier started from a saved file: every listed value equal to what the game
  saved). An older schema has no `values`: its rows show the old ones until the next start. The page is read again when the game starts and when it closes, as the game saves its
  settings on exit. Changing a row the preset sets (`presets.keys`,
  the technique choices among them: each stands for tier switches) saves Custom, so the game keeps that change. No saved preset shows High without saved graphics, else Custom.
- Detect (when `presets.detect` names the game's option, `--recommend-preset <file>`) runs the played version's game, which makes a
  headless Vulkan device (the GPU it would pick), reads the memory and the cores, and writes `{ preset, summary, gpu, integrated,
  videoMemoryMb, memoryMb, cores, problem, software, dlssFrameGeneration, fsr4FrameGeneration, rayQueries }`; the launcher saves `preset` as above and shows `summary`.
  `dlssFrameGeneration` (by name: a GeForce RTX 40 or later, on Windows and not Wine) turns DLSS frame generation on, and `fsr4FrameGeneration`
  (an AMD GPU with FSR 4 ML frame-generation features and a 4.x provider) turns FSR 4 frame generation on when no `frameGeneration` is
  saved yet; a saved on or off is kept. The Vulkan frame-generation provider slider offers FSR 3 (0), DLSS (1) and FSR 4 (2),
  with its independent on/off switch, as in the game's Display settings ([optional ML runtime](render-post.md#fsr-4-frame-generation)).
  Without Vulkan (a Metal-only
  Mac, a driver that fails `vkCreateInstance`) Apple silicon takes the GPU's name from Metal (`Apple M6`) and other machines go by memory
  and cores alone; off macOS the summary names the failure (`no Vulkan device: <problem>`).
  Apple silicon goes by its GPU (`AppleGpuTiers`, an engine choice): the chip's Geekbench 7 Metal score (Geekbench Browser, M1 to M6: the
  base chips 28,496 / 43,540 / 48,180 / 54,230 / 72,805 / 89,357; Pro, Max and Ultra in the class) predicts its frame rate in proportion,
  against an M6 that ran the launcher benchmark's bases scenario at 131 fps Medium, 96 High and 49 Ultra (**Observed** 2026-11-26,
  two runs each, 1920x1080 without an upscaler; GPU time about the whole frame, so GPU-bound). Extreme (35 fps: on Metal it adds the GI
  radiance cache, 64 probe rays and full-size GTAO, `QualityTiers`) is never recommended. The tier is the highest predicted at 60 fps or
  more, Ultra only on an M3 or later (hardware ray tracing): from a score of 40.9k Medium, from 56.1k High, from 109.6k Ultra, Low below: M1 Low; M2,
  M3 and M4 Medium; M5, M6 and the M1 to M3 Pro High (M1 and M2 Max and Ultra too, without ray tracing); the M4 to M6 Pro (M6 estimated),
  the M3 to M5 Max and the M3 to M5 Ultra Ultra. A chip not in the table: a later generation counts as the
  newest, a missing variant is that variant's newest score scaled by the base chips (M6 Pro: M5 Pro x M6 / M5). Under 12 GB of memory Medium at
  most, under 8 GB Potato; a GPU name that is not an Apple chip's goes by memory (Medium from 16 GB, else Low). A GeForce goes by its model against the classes the tiers are meant for (`GeForceTier`: RTX 3060
  Medium, 3070 to 4070 High, 4070 Ti to 4080 Ultra, 4080 Super and 4090 Extreme, other series by their place among these, a GTX of
  three digits and an MX Low, a laptop GPU a class lower); a Radeon by its model (`RadeonTier`: R5 to R9, RX Vega, Polaris RX 460-590
  and entry RX 5300-5500 / 6400-6500 Low, mid-range RX 5600-5700 / 6600-6650 / 7600 / 9060 Medium, 6700 XT-6950 / 7700-7800 / 7900 GRE / 9070 High, 7900 / 9070 XT Ultra; an M, S or Laptop GPU a class lower); an Intel Arc likewise (`ArcTier`: A5, A7 and B Medium, A3, Arc Pro A and laptop GPUs Low); any other card by video memory (under 6 GB Medium, under 12 GB High, under 24 GB Ultra, else Extreme; without ray queries Medium at most); under
  12 GB memory or 6 threads Medium at most. An Intel integrated GPU, a card under 3 GB, under 8 GB of memory or under 4 threads is Potato, any other integrated GPU Low. Off Apple silicon (which goes by its chip) a device without
  ray queries gets no tier whose switches need them (High at most, `QualityTiers.NeedsRayQueries`), and a card's summary says
  `no ray tracing`.
- The launcher detects once by itself (`PresetDetected` in `launcher.json`): when the version Play starts can detect and the game has no
  graphics settings or preset saved yet, so the first start (or first install) of a fresh setup gets a preset; saved settings are kept.
  A failed detection is tried again at the next start.
- The game detects by itself too (`Program.ChooseFirstPreset`), so one started without the launcher gets a preset as well: a plain start
  with neither `graphics` nor `graphicsPreset` saved runs the same probe in a process of its own (`HardwareProbe.ProbeInChild`, at most
  15 s) before the world loads, logs the `hardware` line and takes the preset as the saved one, so the textures are sized for it on that
  start. Not a benchmark (`--play-bench` too), a listing, `--screenshot-after`, `--low-end`, `--meitou` or `--faithful`, and not a start
  whose command line has a world option (a graphics value, a picture, `--headless`, `--no-gpu`, `--gpu`): those start as before. A probe
  that fails or finds no GPU or a software renderer takes nothing.
- Each setting has one control: a switch two plates, Faithful (0) / Meitou (1), a slider with `labels` a drop-down of them, a slider with `modes`
  (named values; render scale's Ultra performance 0.33 to DLAA 1.00) a drop-down of them and Custom with the slider under it, locked to the
  mode's value but under Custom (the game's Display page alike; a value none of them reads Custom), any other slider a slider with a typed value; unsaved, a row shows the game's start value (`shown`). A setting with `shownWhen` (`key`, `value`)
  is shown only while that setting is at that value (the DLSS preset while anti-aliasing is DLSS, the FSR version while it is FSR; the game's Display page alike); with `not`
  at any other value, and with `and` another condition must hold too (older launchers ignore both). A setting with `renderer` (`vulkan`
  or `metal`) is shown only while Play would start the game with that renderer (`PlayRenderer`; no
  `renderer`: always): the Vulkan anti-aliasing and upscaling rows are Vulkan's, and on macOS the schema adds Metal's Display rows
  after the world tick: the switch `metalUseUpscaling` and two trees under it. The switch and `metalRenderDivisor` show a Retina screen's
  defaults (off, screen / 2), every Apple-silicon Mac's own screen's; unsaved, the game takes its screen's ([metal-backend](metal-backend.md)). On: `metalUpscaler` (MetalFX temporal, MetalFX
  spatial, TAA) and `metalRenderScale` (modes). Off: `metalRetinaResolution` (while `fullScreen` is off), `metalRenderDivisor` (while it is on) and `metalUiAtScreenResolution` (always;
  [metal-backend](metal-backend.md)). A look setting that differs from the look's
  value has its name in brass and a Reset link that writes it, and so does its feature's header (for all of them, as in the game); quality and display settings are never marked (the Quality list reads Custom),
  as in the game's menu. Reset graphics, in a footer
  under the scrolling rows, removes `graphics`, `faithfulLook` and `lookPreset` and saves the default `graphicsPreset` (left out, the game
  would take the hardware's at its next start). A top-level Default writes the schema's `default`.
  Whole values are written as integers.
- A slider without `labels` takes a typed value (Enter or leaving the box; Esc restores): the suffix may stay, a comma is a decimal
  point, the value is divided by `scale`, snapped to `step` and clamped; `offText` (Unlimited, Off) means the left end.
- A slider marked `reversed` (terrain detail's error in pixels) is drawn mirrored (`min + max - value`; logarithmic: `min x max / value`),
  so right is always the better end; the value written is unchanged. Texture quality, also reversed, is a drop-down, best first.
- Read-only when the file is unreadable, or its `version` differs from the schema's `settingsVersion` (another layout: the keys may
  mean something else); Reset graphics stays enabled when locked only for an older layout, and the game saves a migrated file right after loading it. Warnings: the game is running (it writes the file on exit), `--low-end` or `--benchmark-baseline` (the game ignores `graphics`).

The Settings page's Language picks the game's and the launcher's language: English, Kenshi's nine languages, the install's `locale/` folders and the
languages Meitou has texts for, marked when Meitou's own texts are not translated. Choosing one writes only the `language` line of the Kenshi
folder's `settings.cfg` (encoding and line endings kept) and remembers the code in `launcher.json` (`Language`, used without a Kenshi folder); at
start the `settings.cfg` value wins. The launcher's labels come from the same `.po` catalogs as the game's Meitou texts
([localisation](formats/localisation.md)), without the mods' `meitou.po`; a string without a translation stays
English. Mod names, news and release notes are data, not translated.
Labels the layout holds are translated by one walk of the visual and logical trees (texts, button captions, placeholders, tooltips; a control
never shown has only logical children). Combo box items are data and not walked, except the label items of the Mac memory
and mod sort boxes (`LabelCombos`); the closed box keeps the content its selected item had when chosen, so a selection-box template redraws it in the
current language rather than a re-selection, which would run the box's change handlers. Texts the code sets later (hints, statuses) go in as
inlines, which the walk leaves alone, or it would put back the first text it saw. A text the code
builds with a value in it is a catalog key with the game's `{1}`, `{2}` placeholders (`Tr("Downloading {1}...", title)`), never an
interpolated string, which no translation could match.

`meitou.user.json` layout (`UserConfig`; **Verified** by loading crafted files through the built game 2026-10-20):
- `version` (no key: 1) is raised when a key is renamed, retyped or reinterpreted; `UserConfig.Migrate` converts older files step by
  step, moving a renamed key only where the new one is missing. A slider whose numbering changes takes a new label instead
  (`UpscalerSliders`). A newer file keeps its `version` and its unknown top-level keys (`[JsonExtensionData]`) when an older release saves.
- A value of the wrong type is dropped by its JSON path and takes its default; the rest stay. Unparsable JSON gives all defaults.
  Either way the file is first copied to `meitou.user.<yyyyMMdd-HHmmss>.bak.json`.

## Mod list

`ModList` (Meitou.Core) holds the discovery and `mods.cfg` rules shared with `LoadOrder`
([overview](formats/overview.md#load-order)):

- Shown as the original launcher shows it: enabled mods in `mods.cfg` order first, then the rest after their header dependencies.
  Mods in a dependency cycle are kept at the end, where the original drops them. Mods not in `__mods.list` are new and start enabled,
  as in the original. **Leave new mods disabled** (engine choice, off by default, `LeaveNewModsDisabled` in `launcher.json`) starts them
  disabled instead and names them in the status line, so a new subscription is not loaded until the player enables it; ports subscribed
  through the port question below still start enabled. Until the list is next saved, toggling it ticks or unticks that load's new mods in
  place, and they stay shown under **Hide disabled mods**; once saved they are in `__mods.list` and no longer new.
- Ctrl+click and Shift+click select several mods; dragging a selected row's handle or body shows a drop insertion line and auto-scrolls
  near the top and bottom edges, committing the move once on release. Alt+Up / Alt+Down, Alt+Home / Alt+End, the row context menu and the
  **Move selected** buttons (top, up 10, up 1, down 1, down 10, bottom) move selected rows together. Unticking a mod moves it past the
  last enabled mod so disabled rows leave no gap inside the enabled load order; ticking a disabled mod moves it into the enabled section.
  Enabled rows show their contiguous load-order index (`#1`, `#2`, …). Alt+arrows and the buttons count shown rows and work in **Load order**
  (`ModListDrag`).
- **List / Kanban** (`ModsViewMode` in `launcher.json`, `ModKanbanBoard`): switches between the vertical list and color-coded category columns
  ordered left-to-right in load order (`ModCategories` and `ModCategoryMap` in `launcher.json`). Each new category picks a distinct random
  color from the dark-theme palette (`ModCategoryPalette`); colors, names and column order are editable, and a first-run button offers starter
  Kenshi categories. Dragging cards within or between columns, or moving categories left/right, reorders `mods.cfg` accordingly (enabled mods
  in category order, then enabled uncategorized mods, then disabled mods). Categorized mods also carry color-coded badges in List view and
  can be assigned from the right-click menu.
- **Check conflicts** (`ModConflicts` / `ModConflictScan`, Meitou.Core; `ModConflictCheck`, `ModConflictsView`): scans enabled `.mod` files
  and asset folders off the UI thread for field-level FCS record conflicts (comparing value hashes so identical writes do not trigger false
  positives), overridden asset files and missing/out-of-order header dependencies. Expected patch overrides (where the later mod declares the
  earlier mod in its `.mod` dependencies or references) can be hidden (`HideExpectedPatchConflicts` in `launcher.json`). Results mark rows
  and Kanban cards with winning/overridden/mixed badges and open an inspectable, filterable report with plain-text clipboard export.
- Search matches names and authors, ignoring case. **Hide incompatible RE_Kenshi plugins** hides DLL plugins without Meitou code,
  a built-in equivalent or their author's word that the mod is compatible with Meitou. An endorsed port is a separate mod. Hidden rows
  retain their enabled state and load order. Select all / Select none act on visible rows.
- The list can show load order, alphabetical order, date added (installed `.mod` file creation time) or last modified (the newest write of
  any file in the mod's folder). Date sorts show newest first. Manual reordering is available in **Load order**.
- Each row has a dates line: a workshop item's download (that newest write) and when its installed version was published on the workshop
  (`timeupdated`, `WorkshopUpdates`), a local mod's last change. **Observed** (Windows Steam library, 42 Kenshi items, a day after
  re-downloading them all): every item's files were written then while `timeupdated` ranged 2018 to 2026, so it is the workshop's publish
  time, not the download; an item updated later had only its changed files rewritten, its `.mod` keeping the earlier write time.
- Every change to the list (a tick, a drag, a preset, Arrange, From save) and Play write `mods.cfg` (enabled `<name>.mod`, list
  order, CRLF) and `__mods.list` (every listed name, plus old names not on disk). These are the files the original game reads, so the mod list applies to it too.
- A folder of `mods` that holds `.mod` files but no `<folder>.mod` gives no mod (the game loads `mods/<name>/<name>.mod`); a warning above
  the list names each such folder and its `.mod` files and says to rename the folder to the file's name (`ModList.FindMisnamedFolders`).
- Discovery and the header reads run off the UI thread while the window opens; until they finish (or when they fail) Play and the
  preset buttons refuse, and nothing is saved, so an unloaded list never overwrites `mods.cfg`.
- The header counts the mods (and, while searching, those shown) and the enabled ones. One button ticks every shown mod, or unticks them
  all once every one is ticked (Select all / Select none). The list scrolls smoothly with the mouse wheel (`SmoothWheelScroll`).
- **Details** (the header, kept as `ModDetailsShown`, on by default) lets the side pane right of the list slide open while a mod is
  selected (shut with none, so not at start): the selected mod's name,
  source and author, its notes (red when the game would refuse it), its `.mod` header dependencies (each one not enabled above it in red),
  its description and its folder. The description's Steam BBCode is drawn (`BbCodeView`: headings, bold, italic, underline, strike,
  links, lists, quotes, code, rules, tables, spoilers, noparse); unknown or unmatched tags stay literal, only http(s) links open and
  `[img]` is a link, never fetched.
- **Hide disabled mods** persists in `launcher.json`. Hidden rows stay in the load order and are skipped by selection and move controls.
- **Copy** opens a menu to copy a clean numbered list of enabled mods (for feedback/bug reports), the selected preset's enabled mods, or the
  shareable list (`Meitou mods v1`, one `+ name` or `- name` per line) for **Paste**. **Paste** previews the local order and missing
  names before applying. **Undo** restores the pre-import list until the next import, mod refresh or launcher restart.
- **Save current preset** updates the selected preset. **Save as preset** saves under a typed name. Both capture the full load order
  and enabled flags, including hidden rows.
- A preset is a named, ordered list of names with enabled flags. Applying one reorders the list. Mods the preset doesn't name go
  to the end, disabled, and mods it names that aren't on disk are reported. Applying saves.
- From save lists the save folders (with `quick.save`) of Meitou's save root, the install's `save` and the per-user Kenshi save folder,
  newest first and labelled by root, and applies the chosen save's CAMERA `mods` list ([save](formats/save.md#camera-type-56-id-1051-the-world-record))
  as an all-enabled preset, without `base` and the core mods. `SaveModList` (Meitou.Core) reads it; **Verified** equal to
  `SaveCamera.Mods` on 22 of the owner's saves (0 to 180 mods).
- An enabled mod that blanks mods above it reads "Empties file paths in N records of A, B, C and K more: it likely belongs above them"
  (`ModBlanking`, `ModRecordScan`, Meitou.Core; [why](animation.md#animation-files)). It counts a record when it is stated whole (flag
  bit 0 clear), empties more of the filename values set so far than it gives itself, and the mod its string id names is enabled above it;
  REMOVED resets the record. Not counted: changes (bit 0 set), the base game's records, stubs for mods that are not enabled, records of a
  renamed mod (the id keeps the old name), and patches that overwrite with full copies instead of blanks. It also names a mod that
  restates another's record with most of its paths cleared, which may be meant (**Observed**: two armour records of one overhaul among
  363 workshop files). The data files are scanned once per list load, off the UI thread (363 files, 131 MB: 0.14 s from a warm file
  cache; a cold start with a long list is not measured), and the list is walked again on every change.
- A mod whose `RE_Kenshi.json` names DLLs (`Plugins`, `PreloadPlugins`) is marked as a plugin mod whose DLLs Meitou ignores
  ([RE_Kenshi](formats/rekenshi.md)), unless it also has `meitou.json`: then only the code-mod note shows. One whose `RE_Kenshi.json`
  declares `"MeitouCompatibleMod": true` and that has no endorsed port reads "Compatible with RE_Kenshi and MeitouClient" instead
  ([data entries](formats/rekenshi-data.md#mods-compatible-with-meitou)). One with `FileRebinds` says they are applied to the map files, one with `SoundBanks` that they load before the game's ([data entries](formats/rekenshi-data.md)).
  The ignored plugin and code mod subtitles use distinct colours.
- A mod Meitou has built in (`CoveredMods`, Meitou.Core, the table the game uses: [RE_Kenshi](formats/rekenshi.md)) says so and names
  the setting it became and that the mod is not run, instead of the plugin or code-mod note.
- An RE_Kenshi plugin (no `meitou.json`) with an endorsed port on the Steam workshop (see [RE_Kenshi compatibility](formats/rekenshi.md),
  matched by workshop item or known `.mod` name) names the port and its maintainer. If a mod has multiple endorsed ports, the row shows
  the first installed one or offers the default. The list identifies installed ports by workshop item or known local `.mod` name. When
  none is installed, the row has a **Get the port** button. The button, and once per mod the first listing in which such a
  mod is enabled and its port is not installed (one question for all of them), shows a table of each RE_Kenshi mod beside its port and
  maintainer and asks whether to subscribe now: **Subscribe** ([Workshop subscribe](#workshop-subscribe); offered only where Steam can
  be asked), **Open its page** (the ports' workshop pages) or No thanks. Each mod asked about on a listing is kept in `launcher.json`
  (`OfferedPorts`) and not asked again. Not asked while another question or the first-start dialog is open. The question says to keep
  each mod and its port both enabled; while they are not (`PortPairs`), the enabled one's row warns that its port, or the mod it ports,
  is disabled (red in the details pane). Both disabled, or a partner not in the list, gives no warning.
- **Get missing ports** (the header, shown while a listed RE_Kenshi mod lacks its endorsed port) asks the same question for every such mod,
  enabled or not; the table scrolls past 320 px.
- A covered workshop item can record the Steam update it was checked against. When the installed copy is newer (its workshop publish time, `timeupdated` in
  `steamapps/workshop/appworkshop_233860.acf`, `WorkshopUpdates`), the row adds that it has updated since, with the date, and that some new
  features may be missing. A local copy has no date and gets no such note.
- Any other RE_Kenshi plugin (not built in, no endorsed port, not declared compatible with Meitou) keeps the ignored-DLLs note and has a
  Request button opening the public wishlist of RE_Kenshi mods (`CoveredMods.Wishlist`), where players ask for one to be covered.
- A mod folder with `meitou.json` is marked as a code mod ([modding](modding.md)); enabled, its code runs, with no question
  ([Trust](modding.md#trust)).
- A code mod's row lists what it requires, loads after and conflicts with, and each refusal the game would make without its code
  (preliminary: DLLs and initialization are checked only at start); **Arrange** proposes an
  order meeting the enabled mods' code and `.mod` header dependencies, applied only when accepted and saved only by Save or Play; a
  contradiction moves nothing and is shown ([dependencies](modding-dependencies.md#launcher)).

## Workshop sync

On Windows, Linux and macOS, **Sync workshop** on the Mods page (`WorkshopSync`, `SteamUgc`, `SteamLibrary`, `MacSteam` in
`Meitou.Core/Steam`) asks the running Steam client to download or update subscribed Kenshi Workshop items and waits for them to install. The
launcher reloads the mod list on completion. Unsubscribing stays in Steam (client or web) or **Remove mod** ([Removing mods](#removing-mods)).

- The button requires an available Steamworks library. On Windows it uses `steam_api64.dll` from the selected Steam installation of Kenshi.
  Linux also needs the selected Steam installation and uses the game's [native library search](#linux-steam-api-library), relative to the
  launcher. On macOS it uses `libsteam_api.dylib` from
  `~/Library/Application Support/Steam/Steam.AppBundle/Steam/Contents/MacOS/Frameworks/Steam Helper.app/Contents/MacOS/`.
  Kenshi has no native Mac build, but Steam can download its Workshop items for an account that owns the game.
- If Steam is closed, the status asks the player to start it and sign in.
- The sync runs in a **child process**: the launcher's own executable started with `--workshop-sync` (`WorkshopSyncChild`, no window), which
  prints `meitou-sync:`-prefixed `progress`, `result` or `problem` lines that `WorkshopSyncRunner` reads. Steam counts the account as playing Kenshi
  until the process that initialised Steamworks exits, not until `SteamAPI_Shutdown`; in the launcher's own process the client then waited on
  "Kenshi" when quitting (**Observed**: `gameprocess_log.txt` tracked the launcher's PID from the sync until Steam itself quit, while the spike's
  short-lived processes were untracked at exit).
- The child sets `SteamAppId`/`SteamGameId` (233860) in the process environment, then calls `SteamAPI_InitFlat` or the older Windows
  `SteamAPI_Init`. Every 0.5 s `WorkshopSyncWatch` runs the callbacks, reads `GetSubscribedItems` and each item's
  `GetItemState` (current = Installed without NeedsUpdate, Downloading or DownloadPending), calls `DownloadItem` for an item that is not current,
  and prints `installed of total` when either changes. It ends once every item is current and neither the subscriptions nor a state has
  changed for 5 s (an engine choice), or stops early when incomplete items remain with no change for 30 s (none pending or downloading), 180 s
  (queued) or 300 s (downloading); then `SteamAPI_Shutdown` and it exits. The runner redirects standard input (`MEITOU_SYNC_WATCH_PARENT=1`) so
  the child also stops on EOF if the launcher crashes or is killed. The mod list is read again at the end. A process that has just
  started as Kenshi gets the client's cached answers: **Observed** (Steam restarted, 3 items subscribed on the Workshop since): the first
  `GetSubscribedItems` listed the 10 old items, the next poll 0.5 s later 13, the new ones `Subscribed|NeedsUpdate`, and the client began
  downloading them without a `DownloadItem` (installed after 3.5, 14.6 and 16.2 s). **Observed** (the owner, with updates pending): a sync
  that read the subscriptions and states once reported every item current, and a second one seconds later found the updates.
- An item unsubscribed keeps its folder while a process runs as Kenshi: **Observed** (one item unsubscribed on the Workshop): its folder was
  still there after a sync had run 60 s, and gone right after the next sync started. So the child also prints the item folders that are not
  subscribed (`unsubscribed <id>...`); the launcher keeps them in `launcher.json` (`WorkshopUnsubscribed`, replaced by each finished sync, an
  item dropped when the Subscribe button subscribes to it or once its folder is gone, one added by Remove mod) and the Mods page leaves them out (`ModList.Discover`), as the original game, which
  asks Steam for the subscribed items, does.
- While it runs, Steam shows the account as playing Kenshi. The button reads **Stop syncing** meanwhile; stopping (or closing the launcher) kills
  the child, Steam keeps downloading by itself.
- Items land in the client's `steamapps/workshop/content/233860/<id>/` (one `.mod` each). `GameInstall.WorkshopDirectory` falls back to that
  folder on macOS when the install is not inside a Steam library, so the launcher and the game find them whether or not Steam is running.

**Verified** (macOS Steam client, the owner's account, 19 subscribed items, 7.3 GB, Kenshi not installed): `SteamAPI_InitFlat` succeeds as app
233860 with the bundled dylib; `GetSubscribedItems` lists all 19; after `DownloadItem` all read state 5 (Subscribed|Installed, before: 9) with their
folders; `SubscribeItem` alone downloads an item within a second (11 KB), `UnsubscribeItem` drops the count and Steam deletes the folder within about
20 s; with Steam closed `SteamAPI_InitFlat` fails ("Could not determine Steam client install directory") and does not start it.
**Observed**: Steam's `content_log.txt` shows the subscriptions' download starting when the first process that queried them ran as app 233860, and
`DownloadItem` only raising its priority ("Priority First"); `GetItemDownloadInfo` reported 0 bytes throughout, so progress is the installed count.

## Workshop subscribe

**Subscribe** in the endorsed-port question has the running Steam client subscribe the account to the ports and download them
(`WorkshopSubscribe`, `SteamUgc`, `SteamLibrary`, `MacSteam` in `Meitou.Core/Steam`), as the button on their workshop pages does.

- The Steam API library is one the user already has (`SteamLibrary.Locate`): the Kenshi install's `steam_api64.dll` on Windows, the Steam
  client's `libsteam_api.dylib` on macOS ([Workshop sync](#workshop-sync)). Without one (a Kenshi without Steam, no Kenshi folder
  set, Linux: the install's library is a Windows DLL) the question has no Subscribe button, only the workshop pages.
- Kenshi's library is an older generation than the client's: no `SteamAPI_InitFlat` (so `SteamAPI_Init`, which gives no reason) and no
  versioned accessors, so `ISteamUGC` and `ISteamUtils` come from the `SteamClient` export's `ISteamClient` by version string,
  `STEAMUGC_INTERFACE_VERSION008` and `SteamUtils008`. **Verified** (Kenshi 1.0.68, Steam): those strings are in `kenshi_x64.exe`, and the
  DLL exports `SteamAPI_Init`, `SteamClient`, `SteamAPI_GetHSteamUser`/`Pipe`, `SteamAPI_ISteamClient_GetISteamUGC`/`Utils`,
  `SteamAPI_ISteamUGC_SubscribeItem`/`GetItemState`/`DownloadItem`/`GetItemDownloadInfo`/`GetItemInstallInfo` and `SteamAPI_ISteamUtils_IsAPICallCompleted`/`GetAPICallResult`.
  A current library's accessors (`SteamAPI_SteamUGC_v0NN`, `SteamAPI_SteamUtils_v0NN`) are found by trying the version numbers.
- It runs in a child process, the launcher started with `--workshop-subscribe <library> <id>...` (`WorkshopSubscribeProcess` in `Meitou.Core/Steam`, shared with
  the game's mod sync), for the reason the sync does and so a library that misbehaves cannot take the launcher down; the launcher
  ends it after 4 minutes. Steam is not started.
- Per item: one already subscribed is left; else `SubscribeItem`, then up to 20 s for its call result
  (`RemoteStorageSubscribePublishedFileResult_t`, callback 1313: an `EResult`, then the id; 16 bytes on Windows, 12 elsewhere). The item
  counts as subscribed when the result is OK or its state has Subscribed. `DownloadItem` is then asked for, and the child waits up to
  90 s for the items to be installed before answering.
- Afterwards the status line names the ports subscribed to (and says when Steam is still downloading) and the list is read again; the
  subscribed ports start enabled (other new mods follow **Leave new mods disabled**). For each port Steam did not subscribe to, a second
  question gives the reason (Steam not running or not signed in, the item unknown, no answer in time, the child failing) and offers its
  workshop page instead.

**Verified** (Windows, Kenshi 1.0.68's `steam_api64.dll`, Steam not running): the child loads the library, `SteamAPI_Init` fails, it
answers "Steam could not be reached" and Steam is not started. **Verified** (same, Steam running, the owner's account, 2026-11-18): the
child subscribed to item 3841575072, which was not subscribed, and answered `item 3841575072 1` after 11 s with the item's folder in
`steamapps/workshop/content/233860/`. **Unknown:** whether that success came from the call result or from the item's state, and every
refusal reason (none was provoked).

## Removing mods

A right click on a mod row opens a menu with **Remove mod** (key hint Del, `ModRemoval`); Delete on the list does the same. It acts on the
selected rows when the clicked one is among them, else selects and removes that row alone. A question (Remove this mod? / Remove N mods?,
the names, what happens to workshop and local mods; Cancel / Remove) comes first.

- A workshop mod is unsubscribed through Steam: the [Workshop subscribe](#workshop-subscribe) child started with `--workshop-unsubscribe`
  calls `UnsubscribeItem` for each item still subscribed, waits up to 20 s for the answer and exits at once, so Steam can delete the folder
  (it does not while a process runs as Kenshi, [Workshop sync](#workshop-sync)). The item counts as unsubscribed when the result is
  OK or its state lost Subscribed. Its id goes into `WorkshopUnsubscribed`, so the row is gone at once; the list forgets the id when it is
  read again and the folder is gone, so subscribing again later shows the mod. **Verified**: Kenshi's `steam_api64.dll` (Steam install)
  exports `SteamAPI_ISteamUGC_UnsubscribeItem`.
- A local mod (the install's `mods` folder) has its folder deleted.
- The removed mods leave the list and `mods.cfg`, then the list is read again (a workshop mod a removed local one of the same name
  replaced shows again). The status names what was removed; a question lists each mod not removed with the reason.
- Disabled, with the reason as its tooltip (Del puts it in the status): while the game runs, while Steam is asked to subscribe or another
  removal runs, while the list loads, and for a workshop mod where Steam cannot be asked (`SteamLibrary.Locate`: Linux, a Kenshi without
  Steam), since Steam downloads again an item whose folder alone is deleted.

## Continue

**Continue** compares the latest direct UDP join in shared history with the newest save and last local Continue launch on activation
and game exit. A newer join shows the server and player count, refreshed every 30 seconds while active. Clicking checks again before
using [Join](#servers). An unanswered query shows *Unavailable* and leaves Continue available to retry. History records connection
attempts, not confirmed seats. For a local save it starts the played version with
`--load <folder>` and the player's current mod list; when the save's CAMERA mod list differs from the active mods or their order,
a prompt lists what changed and asks before continuing. A missing save or conflicting start arguments stop the launch with a status message.

## News

The Home page shows the repository's `news/` folder (format in `news/README.md`): one folder per article,
`<yyyy-mm-dd>-<slug>/index.md` with an optional front matter block (`title`, `date`, `author`, `image`, `video`: the full video's page, a "Full video" button on a video cover) and its pictures beside it, newest
20 first. `news/` is listed through the contents API on `master` (one call, cached with its ETag in `news-cache/`); each
`index.md` downloads from raw.githubusercontent.com and is kept by its folder's tree hash, images by URL, so the page works
offline. Relative image and link paths resolve against the article's folder; a folder without `index.md` is skipped.
Debug builds run from a checkout read its own `news/` from disk instead (found above the executable next to `MeitouClient.slnx`),
to preview posts before they are pushed; the header then says "Debug: local news/". Markdown is parsed by Markdig and drawn
by `MarkdownView` (headings, paragraphs, emphasis, code, links, lists, quotes, code blocks, rules, images); raw HTML is dropped
and links open only for http(s).

News videos are hosted on the site, not in git: `tools/scripts/upload-media.sh` copies them into the `meitou-site` container's
`/usr/share/nginx/html/media` mount on Cloudovna. **Verified** against the 0.15.0 and 0.17.0 videos: Cloudflare serves
`https://meitou.martinvlcek.sk/media/<name>` with HTTP 206 for byte ranges.
**Observed** 2026-10-25: GitHub plays no repository `.webm` in the browser (its file page
offers only the raw file, which raw.githubusercontent.com sends as an attachment), so it cannot host the full video either.

A `.webm` in place of an image is a video (`VideoView`, the post's full width): its first MB is fetched with a Range request (`NewsMediaCache.HeadAsync`, cached as `.head`) for the poster, the whole file (cached like an image) only on the first Play, the button dimmed meanwhile; `WebmFile` reads the
first video and audio track (Matroska elements, Block lacing), and the first decoded picture is the poster under a play button.
A click plays it; then a click or Space pauses and resumes, the bottom bar (shown while paused or hovered) skips 10 s back or forward (or Left/Right) and seeks by click or drag. Every play, resume or seek is a new session from that time: decode from the keyframe before it without drawing, show it, then sound from its first Vorbis packet at or after it (Vorbis can start at any packet). Sessions of all videos run one after another, so two never hold OpenAL's current context. One plays at a time; it pauses when the Home page is left, returns to the poster at the end or when the post is rebuilt.
Pictures: VP8/VP9 through libvpx (`VpxDecoder`, BSD), 8-bit only, converted BT.601 studio range to BGRA. Sound: Vorbis only
(`CodecPrivate` holds the three Xiph-laced headers, fed with the frames to NVorbis as packets), played by OpenAL Soft as 16-bit
stereo or mono; pictures follow the sound's clock, a stopwatch without sound. A late picture is decoded but not drawn. Anything
else (AV1, Opus sound, no libvpx) leaves the video out or silent.
libvpx comes from vcpkg (`VCPKG_COMMIT` in `launcher-release.yml`, libvpx 1.16.0): a publish links its static library into the
executable (`DirectPInvoke`) from the git-ignored `vpx-runtime/<triplet>/` (vcpkg's `installed/<triplet>`; CI builds and caches
it). vcpkg's Windows libvpx is static only, so a Debug build copies `vpx-runtime/x64-windows/bin/vpx.dll`, made from it with
`link /DLL /DEF:vpx.def` exporting the six `vpx_codec_*` calls `VpxDecoder` imports; Linux/macOS Debug builds load the system's libvpx.
**Verified** 2026-10-25: VP8 and VP9 + Vorbis clips from ffmpeg demux and decode in a console check (pictures match ffmpeg's
within rounding, sound length matches), and the win-x64 publish contains libvpx 1.16.0. OpenAL Soft is embedded like Skia (`native/`).

## Servers

The Servers page (`ServersPage.cs`) shows the public server list ([replication](replication.md#server-list)) gathered by the game's own
worker (`Meitou.Online.ServerScan`): a favorite star, each server's name and optional DNS address (full address on hover), players, mode,
mod count, version, relative last-joined time and ping. Favorites stay at the top; the list opens sorted by players descending,
and clicking any column header sorts by that column (flipping direction on repeat click). Search filters by name or address; *Hide full*, *Hide other versions* and *Favorites* leave rows
out; Refresh reads the list again. A direct-connect bar (`host:port`, `udp://`, bare host defaulting to `27015`, or an invite link) starts
the played version on an unlisted server through the same `+connect` path and remembers the address in `meitou.user.json`. While the servers are asked the rows are drawn again as the answers come, but not while the player is at a
row's button (over it, pressing it, waiting for its Join or reading its popup), so no click is lost (#4634). Favorites and last-joined times are shared with the game in `meitou.user.json`. A version other
than the one Play starts (a tag's leading `v` ignored) is in the warning colour with what to do; with no version installed nothing is
marked. Join remembers the join time and starts the played version with `+connect ip:<host>:<port>`, as a join link does. Clicking the mod
count opens the load order. For nonzero counts the launcher asks the server for it (`ClientMessage.ModList`, which every build from protocol 105
on answers whatever the launcher's own protocol; an older server's list is *Unavailable*) and checks
the returned manifest against the scan. Join uses the server order via `--mods-cfg` and the [multiplayer session list](replication.md#mod-parity),
empty for vanilla. If the manifest is unavailable the game handles parity. Join preserves the regular selection and asks
before enabling disabled C# mods.

## Benchmark

The Benchmark page (`Benchmarks/`) runs the game's launcher benchmarks and submits them to the reports service
(`https://gear-pastry-chorus.cloudovna.app`, the game's `FeedbackSender.ServiceUrl`). Everything it writes is under `benchmark/` in the data
folder, never in the installed versions or Kenshi's save folder:
`builds/<version>-<rid>/` (the build, with its `benchmark-scenarios.json`), `downloads/` (a published save's zip, kept), `save/<name>/` (each unpacked save),
`save-copy/<name>/` (made fresh before each run), `proton-prefix/`, `sessions/<version>/<platform>/<scenario>/<tier>/run1|run2/` (the game's
`--benchmark-out`; `submitted.txt` holds the service's id once submitted).

- Build: every game release GitHub lists, marked target or not from `GET /bench/targets`; the newest target is chosen. Install (shown when
  not yet installed) or Start unpacks its zip for the platform (`win-x64` under Proton) into `builds/`, then `--benchmark-list <file>` names
  its scenarios. A version installed in `versions/` that GitHub does not list (a build made from source, such as a `99.0.0-dev` copied there)
  is offered first, never a target (so never submitted); Install or Start copies it anew into `builds/`, so its list is asked for again.
- Platform: the host's build (`native` on Linux, `windows`, `macos`), and on Linux each Proton with a `proton` script in
  `steamapps/common/Proton*` of every Steam library (`libraryfolders.vdf`) or in `compatibilitytools.d/` (Flatpak Steam's are not used).
  Proton runs `python3 <proton> run ./MeitouClient.exe` from the build's folder with `STEAM_COMPAT_DATA_PATH` = `proton-prefix/` (made
  first: Proton refuses a missing one) and `STEAM_COMPAT_CLIENT_INSTALL_PATH` = the Steam folder; every path the game gets (arguments,
  `KENSHI_PATH`) is `Z:` + the path with backslashes. On macOS (`BenchmarkPlatform.Renderer`) Apple silicon runs the benchmark on **Metal** when the
  build's list names it in `renderers` (`--renderer metal` on the probe and every run, no Vulkan loader needed), else on Vulkan with the
  loader's environment like Play, refusing without one. The listing starts the game with neither. Every inherited `MEITOU_METAL_*`
  variable is cleared from the game's environment.
- Choices: scenario check boxes from the build's list (`bases` ticked; before install only `bases`), tiers Potato..Extreme with Medium and the
  tier the played version's `--recommend-preset` names ticked (nothing is saved to `meitou.user.json`) and Recommended / All quick links;
  Ultra and Extreme are greyed ("Needs ray tracing") once a probe said `rayQueries: false`. The estimate is two runs per ticked scenario
  and tier, each its `seconds` plus 90 s (8 min while the list is unknown).
- Start: before the first target benchmark (`AutoSubmit` unset in `launcher.json`), a dialog asks whether to submit results automatically
  after finishing (with an optional handle field); the choice is saved and can be toggled on the Run row. Start then ensures the build and
  list, unpacks the save of each ticked scenario that has one (`BenchmarkSave`), checked against its hash: `bench-bases-2026-10-27` (`ceb2fb18…`) is
  downloaded from DemitriX's release and redownloaded once on mismatch; `stress-base-2026-11-26` (`c672e73c…`) is embedded in the launcher
  (`assets/benchmark/`). A scenario whose save the launcher does not know is skipped with a notice. Then it runs
  `--benchmark-probe <file>` (kept as `Hardware` in `launcher.json`, seeding `MachineId` if empty), then per scenario and tier runs two
  launches of `--benchmark <tier> --benchmark-scenario <id> --benchmark-out <run dir>` plus `--load <save copy>` for a scenario with a save.
  The native game works from the data folder like Play; neither gets Steam's app id variables. Exit 5 (no ray queries) and 7 (unknown
  scenario) skip the session with a notice; 6 (save hash), any other non-zero code, no `result.json`, or 30 minutes stop the Start with the
  reason. Cancel and closing the window kill the game's process tree. Play refuses while a benchmark runs and the page refuses while the
  game Play started runs. When `AutoSubmit` is on and the build is a target, completed unsubmitted sessions are submitted automatically upon
  normal completion.
- Results: one framed table (`BenchmarkTable`) for the chosen build and platform with scenario and tier tabs above it (plus an `All tiers`
  overview when a scenario has multiple tiers, rows clickable to open that tier's groups). Each session shows its `groups` in `result.json`
  order (`all` / Whole run last) with each run's `avgFps`, `p99Ms`, `over33Pct`. A single Submit button submits all unsubmitted complete
  sessions for the build and platform (or resubmits all once every one is submitted); `POST /bench` sends one session per request with both
  runs agreeing on scenario, tier, version and fingerprint, a target build whose version matches `game.version`, and the auto-generated
  machine id (`BenchmarkMachineId`: GPU + OS family slug plus a 6-hex-character SHA-256 suffix of a per-PC OS identifier — Windows
  `MachineGuid`, Linux `/etc/machine-id`, macOS `gethostuuid`, falling back to `InstallId` — never editable and never exposing the computer
  name or raw OS id). The body is `{ installId, handle, machine, platform, target, runs, summary }`: the runs' `result.json` as written,
  run 2's `summary.md`, `machine` = `{id, name: "", notes}`, `cpu`, `gpu`, `ramGb`, `os`, `osFamily` from run 2's `hardware` and
  `resolution` from the primary screen.
- `launcher.json` `Benchmark`: `InstallId` (a GUID made at the first submit or as a machine-id fallback), `Handle`, `MachineId` (generated
  automatically from the probed hardware and per-PC hash, not editable), `MachineNotes`, `MachineLocked` (set by the first accepted submit,
  locking `MachineNotes`), `AutoSubmit` (`null` until asked on first target benchmark or toggled; defaults to `true` and remembered between
  launches), `Hardware`.
- **Verified** (2026-11-23, `BenchmarkSave` run from a scratch program on the published zip, Linux): unpacking, a re-unpack over a changed
  folder and two run copies all give the save hash `ceb2fb18…`. The zip holds the save as its single top folder and stores its folders
  without write permission (`dr-xr-xr-x`), so the launcher adds the owner's after unpacking.
