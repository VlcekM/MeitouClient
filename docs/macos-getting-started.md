# Getting started on macOS

A runbook for playing and developing Meitou on a Mac.

## 1. What you need

- macOS on Apple silicon. Tested on 14.6.1.
- [Homebrew](https://brew.sh)
- .NET 11 SDK (Meitou's `global.json` pins it; .NET 10 is not enough)
- PowerShell 7 (`pwsh`), needed for the `tools/*.ps1` scripts such as `Update-Local.ps1`
- git
- A copy of Kenshi's Windows game files (step 2)

```bash
brew install --cask dotnet-sdk
brew install --cask powershell
brew install git
dotnet --version   # must print 11.x
```

You do **not** need MoltenVK. Meitou renders with Metal directly on macOS. Only `--renderer vulkan` needs a Vulkan loader (`brew install vulkan-loader`).

## 2. Get Kenshi's game files

Kenshi is Windows only, so the Mac Steam app will not install it. Two ways to get the files:

**A. Copy from a Windows PC (simplest).** Copy the whole folder, usually `Steam\steamapps\common\Kenshi`, to the Mac, for example to `~/games/kenshi`.

**B. SteamCMD with the platform forced to Windows**. Kenshi's Steam app ID is 233860. **Replace YOUR_STEAM_NAME with your actual Steam login ID.**

```bash
brew install --cask steamcmd
steamcmd +@sSteamCmdForcePlatformType windows \
  +force_install_dir ~/games/kenshi \
  +login YOUR_STEAM_NAME \
  +app_update 233860 validate +quit
```

SteamCMD asks for your password and Steam Guard code in the terminal.

## 3. Point Meitou at the game

Meitou only finds Kenshi automatically in a Windows Steam library. On a Mac, set the path yourself. Add this to `~/.zshrc` and open a new terminal tab:

```bash
export KENSHI_PATH="$HOME/games/kenshi"
```

`kenshiPath` in `meitou.local.json` also works

## 4. Option 1: Play the Game

Install the Meitou launcher and pick a version or nightly in it. If macOS says the app is from an unidentified developer, right-click it in the Finder and choose **Open**, or clear the quarantine flag:

```bash
xattr -dr com.apple.quarantine /path/to/MeitouLauncher.app
```

The launcher keeps its settings and installed versions in `~/Library/Application Support/Meitou/`.

## 5. Option 2: Develop the engine, Mod the game

```bash
mkdir -p ~/repos && cd ~/repos
git clone https://github.com/Meitou-Modding-Ecosystem/MeitouClientSandbox.git
cd MeitouClientSandbox
```

Build and run with the macOS dev script, which produces `src/Meitou.Game/bin/Release/MeitouClient.app`:

```bash
tools/scripts/meitou-dev-macos.sh --help
```

Any game flag can be passed through it, for example `--continue` or `--list-starts`. See `docs/launch-options.md` for the full list, including the flags for starting a new game and using a custom mods `.cfg` *(check their exact names there)*.

The game writes `log.txt` next to the executable, inside `MeitouClient.app/Contents/MacOS/`. macOS crash reports land in `~/Library/Logs/DiagnosticReports/`.

## 6. Known macOS issues

- **Debug menu key:** on Metal, plain F10 opens graphics settings, so the debug menu is **Control+F10**. On a Mac laptop, also hold **Fn** (Control+Fn+F10), or turn on *System Settings > Keyboard > Keyboard Shortcuts > Function Keys > Use F1, F2, etc. keys as standard function keys*. The in-game help text still says F10.
