# Changelog

All notable changes to **KlinCuy** are documented in this file.

## [1.2.0] - 2026-12-08

### Unified UI & 3D Icons Across All 11 Pages
- Added 6 custom 3D PNG emblems (`icon_storage.png`, `icon_startup.png`, `icon_tasks.png`, `icon_context.png`, `icon_persistence.png`, `icon_settings.png`) so all 12 sidebar navigation items and every feature page `EmptyStateCard` render consistent 3D icons instead of wireframe `FontIcon` glyphs.
- Unified primary CTA buttons (`CmwPrimaryButtonStyle`, WCAG AA Azure-Cyan gradient with `#FFFFFF` text) and frosted glass card surfaces (`CmwGlassCardBrush` and `CmwGlassCardBorderBrush`) across all 11 pages in both Ocean Dark and Frost Light themes.
- Updated `EmptyStateCard` with `IconSource` support and a soft frosted halo matching the Smart Scan hero card.

### Release Notes Under Check for Updates
- Added an always-visible release notes panel directly below **Check for Updates** in **History & Settings** (`ReleaseNotesDisplay`), showing remote GitHub release notes when a newer release is available or the current `v1.2.0` summary when up to date.

### Removed Gmail Cleaner
- Removed the `CleanMyWindows.Gmail` module, `GmailCleanerPage`, and Google Cloud OAuth Desktop integration to keep KlinCuy focused strictly on local Windows maintenance.
- Updated the fifth Smart Scan card from `My Clutter & Gmail` to `My Clutter & Duplicates` (`Large files & duplicates`).

## [1.1.1] - 2026-12-01

### Hotfix
- Fixed `XamlParseException` on startup in `SmartScanPage.xaml` by replacing missing `SubtleButtonStyle` with `CmwActionButtonStyle`.

## [1.1.0] - 2026-12-01

### Smart Care Redesign & Visual Polish
- Redesigned **Smart Scan** into the **Smart Care 5-card mosaic** across Idle, Active Scanning, and Ready-to-Run states with a soft glowing hero, live multi-stage scanning center card, per-module inclusion checkboxes (`Cleanup`, `Protection`, `Performance`, `Applications & Startup`, `My Clutter & Gmail`), direct `Review` shortcuts, and floating circular `Scan` / `Stop` / `Run` CTA buttons.
- Added **Ocean Dark** (`#0A1426` -> `#0F2442` -> `#0D3554`) and **Frost Light** (`#F1F5F9` -> `#E6F0FA` -> `#E0F2FE`) theme-aware shell canvas gradients, frosted glass card surfaces, Azure-Cyan CTA gradients, and 5 semantic card tint brushes while preserving WCAG AA contrast and High Contrast support across all pages.
- Added custom 3D PNG module emblems (`icon_cleanup.png`, `icon_protection.png`, `icon_performance.png`, `icon_applications.png`, `icon_clutter.png`) in the sidebar navigation rail and Smart Care mosaic cards, plus a `v1.1.0` version pill in the title bar.
- Added smooth `EntranceThemeTransition` and Composition pointer hover animations on Smart Care cards and CTA buttons with clean detachment on `Unloaded`.

## [1.0.3] - 2026-11-30

### Single-Instance & Layout Fix
- Enforced single-instance behavior in `Program.cs` (`Local\KlinCuy_SingleInstance_Mutex` + `Local\KlinCuy_Activate_Event`): launching `KlinCuy.exe` while already open restores and focuses the existing window instead of opening duplicate windows, while preserving `--relaunch` for **Relaunch as Admin**.
- Adjusted `SmartScanPage` hero card padding and spacing so the **Scan PC now** button remains completely visible without scrolling on 720p/768p laptop displays.

## [1.0.2] - 2026-11-30

### Branding & Icon Update
- Updated `KlinCuy.ico` (7 resolutions: 16, 24, 32, 48, 64, 128, 256 px), `KlinCuy.png` (1024x1024 squircle), and `klincuy-wordmark.png` from the dedicated **KlinCuy App Logo Design** pack.

## [1.0.1] - 2026-11-30

### In-App GitHub Updater
- Added `IAppUpdateService` and `AppUpdateService` to check GitHub Releases (`AlvinSyahrin/KlinCuy`), compare versions, download `KlinCuy-win-x64.zip`, verify its SHA-256 checksum, extract, and launch a background PowerShell updater script that replaces `KlinCuy.exe` and relaunches cleanly.
- Added an **App Updates** card in **History & Settings** showing the current version, live update status, **Check for Updates** and **Download & Install Update** actions, download progress bar, and a direct **Open GitHub Releases** link.
- Added a non-blocking startup update check in `MainWindow` (3 seconds after load, once per session) with a dismissible `InfoBar` banner when a newer release is available.

### CI/CD Fix
- Fixed `.github/workflows/ci-release.yml` by removing `-p:Platform=x64` from `dotnet build CleanMyWindows.sln -c Release --no-restore` so MSBuild no longer fails with `MSB4126` on the `Any CPU` solution configuration.

### Code, UI & Memory Review Fixes (Carbon / Argon / Neon)
- **Safety & Core**: Hardened `SafetyGuard` against extended/device path prefixes (`\\?\`, `\\.\`, `\??\`) and expanded protected Windows directories; fixed `ByteSize.Format(long.MinValue)` edge case and synchronized `ProcessRunner` output handling.
- **Platform & Security**: Fixed handle and COM object leaks across `RegistryHelper`, `ElevationHelper`, `TasksAndServicesService`, `AutostartService`, `MalwareScannerService`, and `PerformanceOptimizerService`; improved persistence detection accuracy, protected `KlinCuy` and critical Windows processes, and hardened Gmail spam/attachment query safety.
- **WinUI 3 Shell & Memory Hygiene**: Fixed theme-aware brush resolution in `RiskBadge` and `TreemapControl`, detached event handlers and timers on window/page teardown, fixed `CancellationTokenSource` re-entrancy and `DispatcherQueue` marshaling in `PageViewModelBase`, resolved tab toggle desyncs, and unified `InfoBar` severity binding across all pages.

## [1.0.0] - 2026-11-30

### Phase 1: Core Safety Layer & WinUI 3 Shell
- Implemented `SafetyGuard` with **Dry-Run Mode** enabled by default, protected system path blocklist, Recycle Bin deletion (`SHFileOperation`), Quarantine Vault with JSON metadata and restore, and automatic `.reg` registry export before destructive edits.
- Implemented `DpapiSecretStore` using Windows DPAPI (`DataProtectionScope.CurrentUser`) for local encryption of Gmail OAuth credentials and VirusTotal API keys.
- Built the WinUI 3 (`MicaBackdrop` BaseAlt) desktop shell with Light/Dark/System theme switching, `Segoe Fluent Icons`, semantic `RiskLevel` badges (`Safe`, `Caution`, `Critical`) using both icons and text, header Dry-Run toggle, and UAC "Relaunch as Admin" prompt.

### Phase 2: System Cleaners, Uninstaller, Storage & Startup Tools
- **Junk Cleaner (`JunkCleanerService`)**: Scans and cleans temporary files, Windows Update leftovers, crash dumps, and caches across 28+ browsers and desktop apps.
- **App Uninstaller (`AppUninstallerService`)**: Lists Win32, Microsoft Store, Steam, and Epic Games apps, launches native uninstallers, and scans for leftover files and registry keys.
- **Storage Analyzer (`StorageAnalyzerService`)**: Parallel directory tree scanner with interactive treemap drill-down and Explorer/Recycle Bin integration.
- **Large & Duplicate Files (`LargeAndDuplicatesService`)**: Locates large files and exact SHA-256 duplicates with keep-newest/keep-oldest selection.
- **Autostart (`AutostartService`)**, **Tasks & Services (`TasksAndServicesService`)**, and **Context Menu (`ContextMenuService`)**: Full inspection and safe enable/disable/remove with `.reg` backups.

### Phase 3: Security, Persistence, Performance Optimizer & Gmail Cleaner
- **Malware Scanner (`MalwareScannerService`)**: Microsoft Defender integration, hash and heuristic checks, optional VirusTotal lookup, and Quarantine Vault restore.
- **Persistence Detector (`PersistenceDetectorService`)**: Audits Winlogon, IFEO, WMI, Run keys, and other persistence vectors with plain-language explanations and `.reg` backup removal.
- **Performance & Lag Optimizer (`PerformanceOptimizerService`)**: Live CPU/RAM telemetry, safe standby working-set trim, power plan switching, Game Mode and Visual FX toggles, and safe background process throttling guarded by a critical-process blocklist.
- **Gmail Cleaner (`GmailCleanerService`)**: Local Google Cloud OAuth Desktop integration (DPAPI-stored), query builder for Promotions, Social, Updates, Forums, Spam, age filters, and large attachments, moving matched mail safely to Gmail Trash.

### Phase 4: KlinCuy Branding, Localization, Smart Scan & CI/CD
- Rebranded the application to **KlinCuy** (`KlinCuy.exe`) with a custom multi-resolution (`16, 32, 48, 256`) `KlinCuy.ico` icon.
- Added complete bilingual **Indonesian (`id-ID`)** and **English (`en-US`)** localization resources and beginner-friendly copywriting.
- Added **Smart Scan** unified 1-click scan across Junk, Malware, and Autostart.
- Added GitHub Actions CI and Release workflow (`.github/workflows/ci-release.yml`) to build, test, publish portable `KlinCuy-win-x64.zip`, and generate `.sha256` checksums on `v*` tags.
- Added xUnit test coverage across `SafetyGuard`, cleaners, security, performance optimizer, Gmail query builder, and service wiring (`ViewModelWiringTests`).
