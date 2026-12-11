# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A native Windows (WPF) and macOS (Avalonia) launcher for Slay the Spire 2, on .NET 10. It reimplements the Android launcher [ModinMobileSTS/Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher) feature by feature; a local clone usually sits next to this repo at `../Sts2MobileLauncher` and is the reference for behaviour and file formats. User-facing text (UI, error messages, README) is Simplified Chinese; code and comments are English.

## Commands

```bash
dotnet build Sts2Launcher.slnx
dotnet test tests/Sts2Launcher.Core.Tests
dotnet test tests/Sts2Launcher.Core.Tests --filter "FullyQualifiedName~WebDavTests"   # one class
dotnet test tests/Sts2Launcher.Core.Tests --filter ToolsListSearchAndRead             # one test
dotnet run --project src/Sts2Launcher.App                                            # Windows only
dotnet publish src/Sts2Launcher.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
dotnet run --project src/Sts2Launcher.Mac                                            # macOS UI
mac/build-app.sh arm64                                                               # or x64; .app + zip in publish/
```

- `Directory.Build.props` sets `TreatWarningsAsErrors`, nullable and latest C#. xUnit analyzer warnings (e.g. use `Assert.DoesNotContain` rather than `Assert.False(x.Any(...))`) and obsolete APIs (e.g. `Uri.EscapeUriString`) break the build.
- The repo is public; `.github/workflows/release.yml` publishes a Release for `v*` tags using `release-notes/<tag>.md`: the Windows job creates it, then a macOS job adds the arm64 and x64 app zips.
- CI (`.github/workflows/build.yml`) runs on every push to `main`: a windows-latest job uploads the single-file `Sts2Launcher.exe`, a macos-latest job tests and uploads the arm64 and x64 app zips (it is also the only place the real Keychain test runs).
- When developing on non-Windows: Core and tests build and run anywhere; the App (`net10.0-windows`, WPF) can at best compile, so XAML binding mistakes only surface at runtime on Windows. Bindings to read-only properties must be `Mode=OneWay` (`ProgressBar.Value`, `TextBox.Text`, `Run.Text` and `SelectedItem` default to two-way and crash at startup otherwise).

## Architecture

Four projects:

- `src/Sts2Launcher.Core`: all logic, no UI. Internals are visible to the tests.
- `src/Sts2Launcher.App`: WPF MVVM shell. AssemblyName is `Sts2Launcher`.
- `src/Sts2Launcher.Mac`: Avalonia shell for macOS (compiled bindings). It compiles the App's `ObservableObject.cs` and `*ViewModel.cs` by link.
- `tests/Sts2Launcher.Core.Tests`: xUnit. Tests use temp dirs with fake games and MODs (`TestFiles.cs`) and fake `HttpMessageHandler`s for network code (e.g. the in-memory `FakeDav` WebDAV server). They never touch real Steam, the network or real game files.

### Windows and macOS

- Core never checks the OS to decide game behaviour; it asks `GamePlatform.Current` (`Platform/GamePlatform.cs`): depot ID, process names, rendering drivers, user-facing platform names. Tests default to Windows (`TestPlatform.cs`) and switch with `using GamePlatform.Use(GamePlatform.MacOS)`.
- `Games/GameLayout.cs` is the only place that knows where files sit in a game folder (flat Windows folder, or `SlayTheSpire2.app`). On macOS the game loads MODs from `Contents/MacOS/mods`, and writing there can need the "App Management" permission.
- Archive extraction and downloads must keep executable bits and symlinks (`IO/UnixFiles.cs`, which refuses links that leave the root).
- macOS secrets: `IO/KeychainProtector` (AES-GCM, key held in the login Keychain).
- Shared view models must not use WPF or Avalonia types. Anything UI-specific goes through classes that each head implements with the same signatures: `Dialogs`, `SteamDialogs`, `SettingsDialogs`, `NxmProtocol`, `RelayCommand`. A UI change usually needs both `MainWindow.xaml` and `MainWindow.axaml`.
- The macOS build has not been run on a real Mac with the real game; the executable name and `data_sts2_*` folder are read from the bundle rather than assumed.

### Core

- `LauncherService` is the facade the UI uses for games, profiles, the MOD library and launching. It owns `LauncherState`, persisted by `LauncherStore` to `launcher.json`. `LauncherPaths` decides the data root: `%LOCALAPPDATA%\Sts2Launcher` (macOS `~/Library/Application Support/Sts2Launcher`), or `data` next to the exe / `.app` when `portable.txt` exists.
- **Launch flow** (`Launch/`):
  1. `ProfileValidator` checks the profile.
  2. `ModDeployer` rebuilds `mods\_sts2launcher\` in the game folder. Hand-installed MODs in `mods\` are never touched.
  3. `GameSettingsFile` enables MODs and sets their order in the game's `settings.save`, after backing it up.
  4. `GameLauncher` starts the exe directly with `--rendering-driver <x> --force-steam off`. Steam-client launching was removed on purpose, so the game always runs without Steam. Its offline saves live in `%APPDATA%\SlayTheSpire2\default\1` (`SteamService.SaveFolder()`). Every save feature targets this folder.
- **Steam** (`Steam/`, SteamKit2):
  - `SteamSession` talks to Steam's servers directly, never the Steam client. `SteamService` wraps it.
  - `GameDownloader.FetchDepotAsync` downloads depots. The game uses it, and so does the workshop (`WorkshopClient`).
  - Account credentials go through `ISecretProtector` (DPAPI on Windows, Keychain on macOS).
- **Sync engine** (`Steam/Cloud/CloudSync.cs`) is shared by Steam Cloud and WebDAV:
  - Anything implementing `ICloudRemote` can be synced.
  - A per-file SHA-1 baseline from the last sync tells which side changed. A file changed on both sides raises `CloudConflictException` unless the call is forced.
  - Before a pull it backs up through a hook, which both callers point at `SaveSnapshots`.
  - `CloudPaths` is the allow-list of syncable save paths and blocks paths that escape the save folder.
- **WebDAV** (`WebDav/`): `WebDavRemote` reproduces the Android layout exactly (`SlayTheSpire2/saves/<slot>/…` plus `.sts2re/manifest.json` holding SHA-1s) so phone and PC can share a folder. Keep that format compatible. The client refuses redirects and DTDs.
- **Snapshots** (`Saves/SaveSnapshots.cs`): zips in the Android snapshot format, with a `sts2_local_save_snapshot.json` entry listing every path. Restore validates paths, the file list and CRCs before swapping folders. The same class exports/imports plain save ZIPs (Android's "export/import save" format; import accepts one wrapping folder) and copies `profileN` folders between normal and MOD saves: the game uses `modded\profileN` whenever any MOD is loaded (`ModManager.IsRunningModded`), so enabling even the launcher's own MODs switches progress. `MainViewModel.OfferModSaveTransfer` offers the copy at launch when the target side is empty.
- **Supply Station** (`Steam/SupplyStationClient.cs`, `Steam/AnonymousWorkshop.cs`): anonymous Workshop downloads through apricityx's third-party service at `workshop.apricityx.top`, same protocol as the Android `SpireSupplyStationClient.kt`. The station returns a descriptor (DIRECT https link, or UGC: depot key, manifest request code, CDN origins with token queries); UGC content goes through SteamKit2's CDN client and `GameDownloader.WriteManifestAsync` (shared with normal depot downloads). Never send Steam credentials there; never store keys, request codes or tokens. `AnonymousWorkshop` also reads public item details via `ISteamRemoteStorage/GetPublishedFileDetails` (no key) for lookups by ID and update checks without a login. Without a login, browsing and search (`AnonymousWorkshop.BrowseAsync`, same as Android's `SteamWorkshopCatalog.searchPublic`) read the public `steamcommunity.com/workshop/browse` page (its `valve-ssr-data` JSON, or the older HTML grid), then fill details from that API in page order; the Workshop page loads this week's trending items when first opened. Off by default (`LauncherState.UseSupplyStation`).
- **Update check** (`Updates/UpdateChecker.cs`): GitHub `releases/latest` of this repo, compared with the assembly's informational version (set from the tag by the release workflow). It only opens the release page; it never downloads or replaces the exe.
- **MOD sources**:
  - `Mods/ModSourceStore` records where each MOD came from (Workshop or Nexus), for update checks.
  - `Nexus/NexusClient` browses through the keyless v2 GraphQL API. Downloads need the user's API key: premium accounts download directly, others go through `nxm://` links.
  - `IO/SafeZip` extracts zip, 7z and rar archives with limits on size and entry count and rejects unsafe paths.
- **Logs and AI** (`Logs/`, `Llm/`):
  - `LogCatalog` discovers log files.
  - `LogTools` exposes exactly two read-only tools, `search_logs` and `read_lines`, addressed by catalog id (never by raw path). Tool names and arguments match the Android version.
  - `ChatSession` drives any OpenAI-compatible Chat Completions endpoint, non-streaming.
- **Built-in MODs** (`Mods/BuiltinMods.cs`): files under `BuiltinMods/<folder>/` are embedded resources; `LauncherService` installs each into the MOD library at startup (source kind `Builtin`), updates it when its version changes, and remembers versions in `builtin-mods.json` so a MOD the user deleted stays deleted.
- **Per-profile saves** (`Saves/SaveSlots.cs`): the game always uses `default\1`; a profile with `IsolatedSaves` gets its own folder by swapping folders at launch (`GameLauncher.Launch` → `SaveSlots.Activate`), parking the others in `%APPDATA%\SlayTheSpire2\sts2launcher-profiles\<owner>` with `active.txt` naming the current owner. Do not switch to `--clientId` or path patches instead: the local player ID must stay 1 (the ENet host's net ID) or multiplayer saves fail `RunManager.CanonicalizeSave`. Save features take a `SaveTarget` (`LauncherService.SavesOf(profile)`), resolved at use time because launching moves folders; isolated saves get their own snapshot dir, sync baselines and WebDAV slot suffix.
- Secrets (Steam refresh token, Nexus key, WebDAV password, AI key) are each stored through `IO/SecretFile` and `ISecretProtector`. They never go into JSON settings files.

### App

- The macOS head mirrors this look and these pages: `Sts2Launcher.Mac/Theme.axaml` recolours the Fluent controls with the same palette, styles live in its `App.axaml`, and `MainWindow.axaml.cs` keeps the sidebar and `CurrentPage` in step. Change both heads together.
- Appearance follows Windows (`Appearance.cs`): `Palette.Dark.xaml` or `Palette.Light.xaml` from the app mode, or brushes built from the system colours in a contrast theme, swapped live; there is no in-app theme switch. So every palette brush is referenced with `DynamicResource`, both palettes define the same keys (and `HighContrastPalette` maps each one), and text pairs keep 4.5:1 and input borders 3:1 in both palettes. The profile card is artwork with fixed colours (`CardTrimBrush`, `CardEmberBrush`). Ctrl+Enter launches.
- Glass (Liquid Glass translated to Windows): only the functional layer is translucent. On Windows 11 22H2+ the main window gets the system Acrylic backdrop (`Appearance.TrackWindow`: DWMWA_SYSTEMBACKDROP_TYPE, frame extended, transparent composition background) and the window background is `WindowBackdropBrush`; the sidebar (`SidebarSurfaceBrush`, 72%) and the first-run guide panel (`GlassPanelBrush`, 85%, page blurred behind it) sit on it with a `GlassEdgeBrush` hairline. These five brushes are generated in `Appearance.GlassBrushes` from the palette and fall back to opaque colours when "Transparency effects" is off, in a contrast theme or on older Windows. Content (the page column, cards, lists) stays opaque; do not add glass there. The sidebar hides with Ctrl+B or its button and auto-hides below 1000 px wide (`MainViewModel.SidebarVisible`).
- Look and feel: `Theme.xaml` (merged by `Appearance.Install`) holds every font and control template: spire-stone blue-grey, bone text, brass trim (buttons, focus, selection) and ember red only for the home card's MOD-count orb and for problems; KaiTi/Palatino for titles. Keep it quiet (hairline rules, radius 4/6, no glows or extra gradients); the one bold element is the launch profile drawn as a playing card on the home page (`Card*` properties in `MainViewModel`). The main `TabControl` uses the `NavTabControl` style as a plain-text left sidebar; the header doubles as the page title and as the value of `MainViewModel.CurrentPage` (navigation by header text). The first-run guide (`WizardViewModel`, shown until `LauncherState.FirstRunDone`) is an overlay in `MainWindow.xaml`; the home page binds `LauncherService.Stats` (`DashboardStats`). Plain `Window`s built in code pick up the theme through the implicit `Window` style; `MainWindow` sets it explicitly.
- `MainViewModel` owns one child view model per tab: `Steam`, `Workshop`, `Nexus`, `Saves`, `Logs`. Long-running tabs derive from `TaskViewModel`, which runs one cancellable job at a time and drives a progress bar.
- `App.xaml.cs` builds the services and enforces a single instance (`NxmProtocol`: a named mutex, plus a named pipe that forwards `nxm://` links and activation to the running window).
- The launch command calls `SavesViewModel.BeforeLaunchAsync` (WebDAV pull, depending on mode) before launching and `AfterLaunch` (push after the game exits, in full-auto mode) after.

### In-game MODs (`mods/`)

- `mods/Sts2LauncherLan` (net9.0, Harmony patches) is the LAN multiplayer MOD. It references the game's `sts2.dll`/`0Harmony.dll` from `STS2_REFERENCE_DIR`, so it is not in the solution or CI. Rebuild with `mods/build-mods.sh` (or `.ps1`; extra args such as `--no-restore` pass through to `dotnet build`), which copies the DLL into `src/Sts2Launcher.Core/BuiltinMods/sts2launcher_lan/`. Bump the version in `sts2launcher_lan.json` when the DLL changes, or installed copies will not update.
- The game (with `--force-steam off`) already hosts over ENet on port 33771 (host net ID 1); its join screen only connected to 127.0.0.1 with client ID 1000. The MOD prefixes `NJoinFriendScreen.FastMpJoin` with an IP/port form, joins via `JoinGameAsync(new ENetClientConnectionInitializer(peerId, host, port))` with a persistent random peer ID (`user://sts2launcher_lan.json`), postfixes both `StartHostAsync` methods to show local IPv4 addresses, and during `ProgressSaveManager.UpdateWithRunData` reports the game's net ID as the local player ID so clients get post-run progress. Members are patched by name, so check them against each new game version.
- The LAN MOD also names players (`Host` / `Player NNNN`, own name from settings) and appends `compatibility_mod_names` to `ModManager.GetGameplayRelevantModNameList` (what `PeerVersionInfo` compares). Its settings file `%APPDATA%\SlayTheSpire2\sts2launcher_lan.json` is shared with the launcher (`Lan/LanSettingsFile`, which only touches `player_name` and `compatibility_mod_names`). `LanIdentity.cs` (name → peer ID, same SHA-256 mapping as the Android launcher) is compiled into Core too.
- `mods/Sts2LauncherTools` (`sts2launcher_tools`) carries out launcher requests left as flag files in the save account folder; so far `sts2launcher_unlock_all.flag` (`LauncherService.RequestUnlockAll`), applied after `SaveManager.InitProgressData` by running the game's own `UnlockConsoleCmd` with `all`. It also adds the singleplayer pause menu's retry button (`QuickRestart.cs`), which reloads the autosave with the same calls as the main menu's continue button.
- `mods/Sts2LauncherBigRoom` (`sts2launcher_bigroom`, `affects_gameplay: true`) allows 5-16 players: widens the lobby seat field from 2 to 4 bits and the player list length from 3 to 5 (`WireFormat.cs`; all or nothing with the capacity patches), and adds campfire seats and treasure relic holders. The host's limit is `max_players` in `sts2launcher_lan.json`; `RoomSize.cs` is compiled into Core too.
- Patches can be checked without running the game: load the real `sts2.dll` in a console app on .NET 9 (the game's Harmony does not support .NET 10), apply the MOD's patch classes by reflection and round-trip the lobby messages. On an ARM machine, re-tag a scratch copy of the x64 assemblies first. Stub `GD.Print` and `OS.GetUserDataDir` (native Godot calls crash outside the game), call each MOD's `[ModInitializer]` method and `RuntimeHelpers.PrepareMethod` every MOD method. Last verified: the shipped DLLs of all three MODs on v0.114.0 (all patches applied, no missing members; the patched game methods are unchanged from v0.113.1).
- `Endpoint.cs` is pure logic and is also compiled into the tests. Never commit game files or decompiled game code.

## Roadmap context

The work follows agreed phases:

1. Local launcher.
2. Steam login, downloads and cloud saves.
3. Workshop and NexusMods.
4. Snapshots, WebDAV and logs/AI.
5. In-game features as PC MODs: LAN play done (needs real two-PC testing). Per-profile save isolation done.
6. Android-parity extras done: player name/ID and compatibility MOD names, unlock-all, normal/MOD save transfer, MOD auto-fix, update check, save ZIP import/export, Supply Station, first-run guide, home dashboard, redesigned UI, quick restart, rooms over 4 players. Quick restart and big rooms have not been played in the real game yet.

Steam, Workshop, WebDAV and AI features are covered only by fakes in tests, not against real services.
