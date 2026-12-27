# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

GameHelper2 is a Windows x64 .NET 10 overlay for Path of Exile 2. It attaches to the running game process, reads game state out of its memory, and renders an ImGui overlay (via `ClickableTransparentOverlay`). Functionality is delivered through dynamically-loaded plugins. There are no automated tests in this repo.

## Build & run

- **Target:** `net10.0-windows`, `win-x64`, `PlatformTarget=x64` (solution platform is shown as `Any CPU` but output is always x64). Requires the **.NET 10 SDK** (Desktop Runtime alone is not enough).
- **Always build the whole solution**, not individual projects. `Launcher` and each plugin have `AfterTargets="Build"` MSBuild `Copy` steps that stage their DLLs/assets into the GameHelper output folder. Building just `GameHelper` produces an app with no launcher and no plugins.

```powershell
dotnet build GameOverlay.sln -c Release       # or -c Debug while developing
```

- **Output / run dir:** `GameHelper\bin\<Config>\net10.0-windows\win-x64\`. Launch `Launcher.exe` from there (it locates and starts `GameHelper.exe`). Run with the same privilege level as the game — if the game is elevated, run elevated, or the overlay won't attach.
- Close any running overlay before building `Release` or editing runtime `settings.txt` (it overwrites config files on exit).
- `Launcher.exe` requires elevation and spawns the randomized executable with `WorkingDirectory = gameHelperDir`. `GameHelper/Program.cs` also calls `Directory.SetCurrentDirectory(AppContext.BaseDirectory)` at startup before `State` resolves relative `configs/` and `Plugins/` paths.
- From automated shells/agents, launch detached via `explorer.exe 'E:\Projetos\GameHelper2Fork\GameHelper\bin\Release\net10.0-windows\win-x64\Launcher.exe'` (or `explorer.exe 'C:\Users\swluc\Desktop\GameHelper2.lnk'`), because `Start-Process` children terminate with the shell job object. Because the process runs elevated, verify startup from a non-elevated shell using the randomized exe name in `tempFileLocations.dat` plus updated timestamps in `configs\plugins.json` and `Plugins\*\config\settings.txt` (`Win32_Process.ExecutablePath` and `Process.Modules` are hidden without elevation).
- Do **not** upgrade `SixLabors.ImageSharp` past `3.1.12` (3.2.x fails build on license check; the `NU1902`/`NU1903` warnings are expected).
- `NuGet.config` (repo root) adds the `veldrid-prereleases` myget feed required by `ClickableTransparentOverlay`.

## Architecture

**Three core projects + plugins:**
- `GameHelper` — the overlay executable and all core runtime services.
- `GameOffsets` — native struct layouts (`Objects/`, `Components/`) and the signature `Pattern[]` (`StaticOffsetsPatterns.cs`) used to locate game data in memory. Has no dependency on `GameHelper`.
- `Launcher` — thin wrapper that finds/updates/launches GameHelper; copied into GameHelper's output.
- `Plugins/*` — each is a separate class library referencing `GameHelper` with `<Private>false</Private>` (do not copy GameHelper's DLLs), then a `CopyFiles` target stages the plugin DLL + assets into `...\win-x64\Plugins\<ProjectName>\`.

**`Core` (static, `Core.cs`)** is the central hub. It exposes everything plugins read: `Core.Process` (the attached `GameProcess`), `Core.States` (game state tree), `Core.CurrentAreaLoadedFiles`, settings, and caches. It owns startup coroutines that wire each `RemoteObject`'s `Address` to a resolved static address.

**Coroutine event loop (not async/await for the hot path).** The whole app runs on `Coroutine` (Daniel Cronqvist's lib) driven from `GameOverlay.Render()`, which ticks the handler and raises events each frame in order: `PerFrameDataUpdate` → `PostPerFrameDataUpdate` → `OnRender` → `OnPostRender`. Code subscribes by `yield return new Wait(SomeEvent)` in an `IEnumerator<Wait>` coroutine. Events live in `CoroutineEvents/` (`GameHelperEvents` = lifecycle/render, `RemoteEvents`, `HybridEvents`). Render and event dispatch wrap every handler in try/catch — a throwing coroutine logs but doesn't crash the frame.

**Memory reading model.** `GameProcess` continuously finds the game process and resolves the signature patterns into `StaticAddresses`, firing `OnStaticAddressFound`. `RemoteObjects/` types derive from `RemoteObjectBase`: you set their `.Address` and they read/parse memory lazily (re-reading only when the address changes, unless `forceUpdate`). `RemoteObjects/Components/` mirrors the game's entity-component layout (`Actor`, `Life`, `Positioned`, `Render`, etc.), with matching byte layouts in `GameOffsets/Objects/Components/`. Actual reads go through `Utils/SafeMemoryHandle` (the single `OpenProcess(VirtualMemoryRead)` handle, using `stackalloc`/`ArrayPool<byte>` to avoid hot-path allocations) and `ProcessMemoryUtilities`. Plugins must use `Core.Process.TryReadMemory<T>`, `Core.Process.TryReadBytes`, and `Core.Process.TryReadMemoryArray<T>` rather than opening duplicate `OpenProcess` handles.

**Screen-capture exclusion (`StreamHide`).** `Utils/StreamHide.cs` applies `SetWindowDisplayAffinity(..., WDA_EXCLUDEFROMCAPTURE)` across this process's top-level windows when `Core.GHSettings.HideOverlayFromCapture` is enabled.

**Global read-only kill-switch (`ReadOnlyMode`) & alert audio (`AlertSound`).** `Core.GHSettings.ReadOnlyMode` blocks `MiscHelper.KeyUp`, `MiscHelper.KillTCPConnectionForProcess`, `PickupHelper/Native.LeftClick`, and `QuickStash/NativeInput.{MoveCursor,CtrlLeftClickAt}`. `Utils/AlertSound.cs` plays non-blocking `.wav` / `MessageBeep` alerts with cooldown for `KillCounter`, `TradeAlerts`, and `PreloadAlert`.

**Patch-day sync.** Run `sync-upstream.ps1` from the repo root to fetch/merge `upstream/main` (`gahehe/GameHelper2Fork`) and rebuild `Release`.

**Settings/config.** `Core.GHSettings` and plugin settings are JSON loaded via `Utils/JsonHelper` (Newtonsoft). At runtime, config is written next to the exe: `configs\core_settings.json`, `configs\plugins.json`, and `Plugins\<Name>\config\`. These are gitignored runtime data.

## Plugins

To author a plugin, copy `Plugins/SamplePluginTemplate/Changeme`. A plugin is exactly **one `sealed` class deriving from `PCore<TSettings>`** (where `TSettings : IPSettings, new()`) — `PManager` rejects assemblies that don't have exactly one. Override `OnEnable(bool isGameOpened)`, `OnDisable`, `DrawSettings`, `DrawUI`, `SaveSettings`.

- `PManager` loads each plugin into its **own collectible `AssemblyLoadContext`** so it can be hot-unloaded (DEBUG builds support reload; unload runs repeated GC to release the ALC).
- The plugin DLL filename **must match its directory name** (`PluginName*.dll` in `Plugins\PluginName\`), or it won't be discovered.
- `DrawUI` is called every frame for enabled plugins via the `OnRender` coroutine (wrapped in profiling + try/catch). Read game data through `Core.*`.

## Localization

Overlay text is translated through keyed JSON resources. There are **two parallel systems** — pick the one that owns the text:

- **`GameHelper.Localization.OverlayLocalization`** (static) — **core/overlay** text (settings window, core popups). Resources live in `GameHelper/Localization/<lang>.json` and are staged to the output root by a `None Include="Localization\*.json"` in `GameHelper.csproj`.
- **`GameHelper.Localization.PluginLocalization`** (instance) — **plugin** text. Every `PCore<TSettings>` exposes it as `protected PluginLocalization PluginText`. Each plugin owns its resources under `Plugins/<Name>/Localization/<lang>.json`, staged next to the plugin DLL by `Plugins/Directory.Build.targets` (auto-imported for every plugin project — no per-plugin `.csproj` change needed). A `static` helper (see AutoHotKeyTrigger's `AhkText`) is the pattern when a static class needs `PluginText` it can't reach through `this`.

Both expose the same four functions:

- `T(key, fallback)` — plain text.
- `F(key, fallback, args...)` — `string.Format` with the current culture.
- `Label(key, fallback, id)` — appends a hidden `##id` so the ImGui ID stays stable across languages while the visible text changes.
- `Title(key, fallback, id)` — appends `###id` for windows / tabs / collapsing headers (visible title localizes, ID stable).

`fallback` is the English string, returned only when the key is missing from both the current language and `en-US.json`; keep it matching `en-US.json`. Language is chosen by the user via `Core.GHSettings.UiLanguage` (an `OverlayLanguage`) — a dropdown in Settings → General. Supported: `en-US`, `fr-FR`, `de-DE`, `es-ES`, `ja-JP`, `ko-KR`, `pt-BR`, `ru-RU`, `th-TH`, `zh-CN`, `zh-Hant`; `en-US.json` is the baseline and other files may be partial (missing keys fall back to English).

Key naming: `settings.<section>.<name>` for the settings window, `<feature>.<name>` elsewhere — lower-case dotted, descriptive rather than a copy of the English text. A plugin's `plugin.description` key is shown in the plugin-manager list via `PCore.GetDescription()` (override it to change the source). Full authoring guide: `GameHelper/Localization/README.md`.

Do **not** reintroduce the old `OverlayLocalization.L(english, german)` / `IsGerman` bilingual shim — it was removed in 2.5.0; all text goes through the keyed system above.

## Memory offset / patch-day recovery

When PoE2 patches, the app breaks until offsets are refreshed — this is a recurring core maintenance task. Two independent layers:
1. **Signature patterns** (`GameOffsets/StaticOffsetsPatterns.cs`, 6 patterns) — recovered via Ghidra + the `OffsetRecoveryFramework.java` script in `C:\Users\Gordin\GameHelper2-Offset-Recovery-Framework`. The `^` token in a pattern marks `BytesToSkip` (logic in `GameOffsets/Pattern.cs`). Usually survive minor patches.
2. **Struct field offsets** (`AreaInstanceOffsets.cs`, `Actor.cs`, `InGameStateOffset.cs`, etc.) — NOT covered by the script; recover from **live memory** using the in-code debug scanners (e.g. in `AreaInstance`) that signature-match struct layouts, seeded with a base address from the DataVisualization debug window.

See the `patch-day-offset-recovery` and `ghidra-mcp-setup` entries in Claude memory for the full procedure.
For PoE2 struct offsets verified via static RE (`DiesAfterTime`, `Actor.CurrentAction`, `CurrencyExchange` L2 book and open-order slots), run `pwsh -NoProfile -File scripts\zword-offset-doctor.ps1` after a patch to check `PASS`/`DRIFTED` status automatically.

## Conventions

- File-scoped `using` inside the namespace block, XML doc comments, `// <copyright>` header on each file. Nullable enabled; `1591` (missing-doc) warning suppressed.
- Code comments referencing `F-0xx` / audit findings point to a prior security/correctness audit — preserve the reasoning when touching that code (e.g. the no-`Environment.Exit` rule in `Program.cs`, the ALC unload dance in `PManager`).
- `AutoHotKeyTrigger`'s `DynamicCondition` keeps `AllowNewToEvaluateAnyType = false` so imported profile JSONs cannot instantiate arbitrary .NET types.
- `GameOverlay.sln` builds 16 plugins: `Atlas2`, `AutoHotKeyTrigger`, `CampaignGuide`, `ExpeditionPlanner`, `HealthBars`, `KillCounter`, `LootValue`, `PickupHelper`, `PlayerBuffBar`, `PreloadAlert`, `QuickStash`, `Radar`, `RitualWispAlert`, `SekhemaHelper`, `TradeAlerts` (whose read-only MV3 browser extension is staged under `Plugins\TradeAlerts\Extension\`), and `WorldDrawing`. Only `SamplePluginTemplate` is excluded from the main solution.
- Read-only helper rules: `KillCounter`, `ExpeditionPlanner`, `CampaignGuide`, and `TradeAlerts` (alert-only WebSocket bridge on `127.0.0.1:12345-12349`, no cookies or clicks) never write game memory, patch GGPK files, or automate input.

## PoE2 1.0 Rules, Orbs, Hotkeys & Pitfalls

### Reserved Hotkeys (NEVER collide!)
- **`F1`**: PoE2 native performance graphs.
- **`F3`**: **Bulk Waystone/Tablet Roller** (Start/Stop).
- **`F4`**: `QuickStash` dump / `ExpeditionPlanner` auto-placer.
- **`F5`**: **RESERVED FOR `/hideout` (Awakened PoE/macros/user habit) — NEVER bind automation to `F5`!** *(Note: `PickupHelper.PickupHoldKey` defaults to `VK.F5` upstream; do not reuse `F5` for new features.)*
- **`F6`**: `LootValue` Auto-Vendor / Disenchant.
- **`F7` / `F8`**: `LootValue` Craft Coach.
- **`F9`**: `LootValue` Ange Auto-Trader / Core `DisableAllRenderingKey`.
- **`F10`**: `WorldDrawing` Combat Hit-Lab / Core `ElementFinderHotKey` / `AutoHotKeyTrigger.DumpStatusEffectOnMe`.
- **`F11`**: `AutoHotKeyTrigger` AutoQuit.
- **`F12`**: Core MainMenu.
- **`ESC`**: Universal emergency stop for all input automation.

### PoE2 1.0 Currency Orb Rules (NEVER use PoE1 rules!)
- **NO `Orb of Scouring` and NO `Orb of Alteration`** exist in PoE2.
- **Scroll of Wisdom**: Identifies non-Normal unidentified items (`Mods.IsIdentified == false`).
- **Orb of Transmutation**: Normal → Magic (1 mod).
- **Orb of Augmentation**: Magic (1 mod) → Magic (2 mods).
- **Regal Orb**: Magic → Rare (**keeps** existing Magic mods + adds 1).
- **Orb of Alchemy** (0.3.1+/1.0): Normal **OR Magic** → Rare (**discards** existing Magic mods and rolls **4 fresh mods**). Use `Alch` directly on Magic Waystones/Tablets to skip Augment/Regal!
- **Exalted Orb**: Adds 1 random mod to Rare with open slot (up to 6 on Waystones/gear).
- **Chaos Orb**: Rare-only — removes 1 random mod and adds 1 new mod.
- **Vaal Orb**: Corrupts item unpredictably and locks it (`Base.IsCorrupted`).
- Always batch clicks by orb type with **`Shift` held** (right-click orb ONCE, hold `Shift`, left-click matching targets; click in-place for repeated Exalts on the same slot; always release `Shift` in `finally`).
- Always ignore `Shard`, `Greater`, and `Perfect` currency tiers during standard bulk auto-detection.

### Native PoE2 1.0 Features (Do NOT duplicate)
- Death summary screen, Omen/Whittling preview, Async Trade, Stash Tab Affinities, and Doryani/Hooded One Ctrl+Click full-inventory identify are already native in PoE2 1.0.
- The operator plays **solo** — do not propose party features.

### Memory, Focus & Automation Pitfalls
- **Entity swap on orb apply**: Applying an orb in PoE2 can allocate a **new** `Entity` pointer (`ItemAddress`) in the same slot. Always re-resolve the live pointer via `ResolveLiveItemAddressAt(panelAddress, clientX, clientY)` after clicking instead of re-reading the stale pointer.
- **Native item flags** (verified via `zword-offset-doctor.ps1`, 44/44 PASS):
  - `Base.IsCorrupted` = `Base + 0xC7` bit `0x01`; `Base.IsTwiceCorrupted` = bit `0x40`. Never guess corruption from `BaseItemName` or `EnchantMods`.
  - `Mods.IsIdentified` = `Mods + 0x90 != 0` (or `Rarity.Normal`).
  - `Mods.IsMirrored` = `Mods + 0x264 != 0`.
- **Foreground & focus**: Use `Core.Process.ForegroundOrOverlay` for interactive ImGui windows so clicking buttons does not flicker/hide menus. Call `Core.Process.FocusGameWindow()` (uses `AttachThreadInput` + `BringWindowToTop` + `SetForegroundWindow`) on the UI thread when starting automation, and check `Core.Process.IsGameForegroundLive()`.
- **Ultra-Instinct Auto-Dodge**: Keep `lethalDodgeZones` strictly separate from `activeDangerZones`. Trigger auto-dodge ONLY on imminent bombs/Volatiles (`TimeLeft <= 0.65s`) and **Boss** heavy slams/cones directly on the player — never on ground effects or trash projectiles.
- **Build safety**: Before `dotnet build -c Release`, stop ONLY the randomized GameHelper exe locking `GameOffsets.dll` (check MSBuild `locked by:` PID). **NEVER kill `PathOfExile.exe`!**
