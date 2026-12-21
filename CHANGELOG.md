# Changelog

All notable changes to **VSLayout Studio** are documented in this file.
This project adheres to [Semantic Versioning 2.0.0](https://semver.org/).

## [0.14.3] - 2026-12-21 (build 20261221)

### Fixed
* **Maximized Window Taskbar Clipping:** Added `WM_GETMINMAXINFO` handling so maximizing the borderless window respects the active monitor's taskbar work area (`rcWork`), removing the redundant `Margin="7"` workaround.
* **Visual Studio Channel Dropdown Display:** Overrode `VsChannelDefinition.ToString()` to return `DisplayName` so the custom `ComboBox` template renders `"Visual Studio 2026 (18) — Stable"` instead of the raw record string.

### Changed
* Removed the `"64-bit · .NET 10 LTS · Concurrent"` line from the sidebar footer.
* GitHub Releases now attach only the single `VSLayoutStudio-v0.14.3-windows-x64.zip` archive (with `LICENSE`, `CHANGELOG.md`, `README.md`, `SHA256SUMS.txt`, and `VSLayoutStudio.Core.pdb` bundled inside) plus the SignPath Foundation attribution line in release notes.

## [0.14.2] - 2026-12-21 (build 20261221)

### Fixed
* **`response.json` `channelUri` Validation:** Always writes a valid absolute URI (`channel.ChannelUri`, falling back to `file:///` URI) instead of relative `.\ChannelManifest.json` or omitting it, fixing Visual Studio Installer errors `'.\ChannelManifest.json' is an invalid URI for '--channelUri'` and `'--channelUri is required with --installChannelUri'`.
* **Dashboard Buttons & Live Feedback:** **Refresh Online** now displays immediate `Fetching...` / error states on **Dashboard**; **Clean**, **Verify**, and **Fix** switch to **Activity Log** with live progress banners.
* **UI Wiring Audit Fixes (`W1–W5`):** Added missing **Arch** (`x64` / `arm64` / `all`) dropdown on **Dashboard**, confirmation dialog before **Purge Selected Orphans**, stale state reset when switching channels, live `CommandPreviewText` updates on catalog selection changes, and clipboard copy confirmation.

### Changed
* Renamed the first sidebar tab from `Overview & Update` to `Dashboard`.

## [0.14.1] - 2026-12-21 (build 20261221)

### Fixed
* **VS 2026 Online Manifest Parsing:** Accepted `.vsman` (`VisualStudio.vsman`) catalog payloads inside Microsoft's `ChannelManifest.json`, fixing `Unable to locate Catalog.json payload URL inside ChannelManifest for 'VisualStudio.18.Release/...'`.
* **Canonical Apache License 2.0:** Replaced `LICENSE` with the verbatim Apache-2.0 text so GitHub reports `Apache-2.0` instead of `NOASSERTION`.

## [0.14.0] - 2026-12-21 (build 20261221)

### Added
* **Author Credits & Apache License 2.0:** Added verbatim `LICENSE` (Apache-2.0), bundled alongside `VSLayoutStudio.exe` in every build/release (`ExcludeFromSingleFile="true"`), updated assembly/repository metadata (`Varun Agarwal`, `Sentinel Labs`), and added an **About & License** card in **Kit & Settings** plus a subtle left-rail attribution.
* **Build Metadata:** Added `20261221` build info (`0.14.0+20261221` / `0.14.0+20261221.<sha>`) across `Directory.Build.props`, UI, CLI, crash reports, User-Agent, and release artifacts.

### Changed
* Rewrote `README.md` around the core problem statement, 5-tab GUI workflow, and `Apache-2.0` licensing.

## [0.12.0] - 2026-12-21

### Added
* **5-Tab Workflow & Activity Log Overhaul:** Split **Activity Log** and **Kit & Settings** into separate views; added `VsLogLineParser` (strips `[PID:TID][ISO]`, converts to local time, hides `BEGIN:` noise in Summary mode, short source tags), dark-native WPF control templates (`ScrollBar`, `ListBox`, `ComboBox`, `CheckBox`, `DataGridRow`/`DataGridCell`, `PasswordBox`), log filters (`Errors/Warnings`, `Raw VS Log`, search, `Copy`, `Clear`), and smart auto-scroll.
* **Auto-Scan, Auto-Detect & Missing Controls:** Automatic local layout scan on startup and path change, channel auto-detection from `layout.json`, offline import retention, `Languages` selector bar, `ProxyPasswordBox`, pipeline switches (`RefreshBootstrapper`, `SyncOfflineKit`), collapsible command-line preview, and auto-save on close.
* **Core Hardening & Diagnostics:** Scoped preflight diff (`CatalogDependency.TargetId`), redacted support bundles, deduplicated `dd_*.log` findings, hardened Archive catalog cleanup, and official exit code `1603` guidance (missing `productarch=arm64` payloads on `x64`-only layouts).
* **Automated GitHub Releases:** Workflow now publishes build artifacts to GitHub Releases on `v*` tags.

### Fixed
* TwoWay sidebar rail binding (`SelectedNavIndex`), maximized borderless window edge clipping, and `PathHealthText` color binding (`SuccessBrush` vs `DangerBrush`).

## [0.10.0] - 2026-12-21

### Added
* **64-Bit .NET 10 (LTS) WPF Windows Application** (`win-x64`, ~1 MB framework-dependent build requiring .NET 10 Desktop Runtime x64, plus optional `-SelfContained` build for air-gapped machines) with Dark/Light Fluent themes and left navigation rail.
* **Evergreen Bootstrapper Manager:** Auto-downloads latest `vs_enterprise.exe` (and Professional/Community/BuildTools) for VS 2022 (`17/release`, LTSC) and VS 2026 (`18/stable`, Insiders) with `ETag` smart-skip, 500 KB minimum size guard, and Windows Authenticode verification (`WinVerifyTrust` + `CryptQueryObject`).
* **Live Catalog & Drift Migration Resolver:** Fetches live `ChannelManifest.json` and SHA-256 verified `Catalog.json`; imports `Download.bat`, `VS_Components.txt`, `.vsconfig`, and `layout.json`; detects version-pinned, drifted, redundant, out-of-support, and removed IDs with 1-click auto-migration.
* **Pre-Flight Change & Disk Impact Preview:** Diffs local vs. live catalog packages, checks `< 80`-char path rule, disk headroom, UAC elevation, and blocking VS processes.
* **Two-Layer Cleanup:** Preserves pre-update `Catalog.json` snapshots in `.vslm-backups\old_catalogs\` alongside `Archive\<GUID>\Catalog.json` for resilient `--clean`, plus a multi-core Dry-Run Deep Orphan Audit.
* **Automatic Config Rollback Snapshots:** Timestamped backups of `layout.json`, `response.json`, `layout.vsconfig`, and `ChannelManifest.json` with 1-click restore.
* **Offline Client Deployment Kit Generator:** Generates `Offline-Install.cmd`, `Install-Certificates.ps1`, and synced `response.json` (`removeOos: true`).
* **Headless CLI Mode:** Full Task Scheduler / Patch Tuesday automation via `VSLayoutStudio.exe` CLI flags.
* **Diagnostics, Crash Logger & Support Bundle:** Official Microsoft exit-code decoder, `%TEMP%\dd_*.log` scanner, `%LOCALAPPDATA%\VSLayoutStudio\Logs\latest-crash.log` crash reports, and 1-click `.zip` Support Bundle export.
* **Enterprise Proxy & Retry Resilience:** System/PAC proxy support, custom authenticated proxy, and exponential backoff with jitter.
* **Race-Condition-Free Concurrency & Test Suite:** Immutable snapshots, `LayoutLockManager` (`SemaphoreSlim` + exclusive OS lock file), `LatestWinsCoordinator`, `AtomicFileWriter`, deadlock-free `ProcessRunner`, and xUnit concurrency stress tests.
* **Brand Assets:** Added 512×512 PNG logo (`assets/logo.png`) and multi-resolution Windows icon (`assets/VSLayoutStudio.ico`), embedded as application icon and sidebar logo.

### Fixed
* **Startup & UI Crashes:** Replaced relative theme `ResourceDictionary` URI with explicit pack URIs in `App.xaml.cs`, fixed unquoted `{0}` `StringFormat` bindings and `ProgressBar.Value` `OneWay` binding mode in `MainWindow.xaml`, set explicit `FontFamily`/`FontSize`/`Foreground`/`Icon` on `<Window>`, and guarded `MainViewModel` startup settings and shutdown dispatcher calls.
* **Authenticode Verification on PE Binaries:** Replaced `X509CertificateLoader.LoadCertificateFromFile` with `crypt32.dll` (`CryptQueryObject` + `CertEnumCertificatesInStore`) in `BootstrapperService.cs`.
* **Async Cross-Process Locking:** Replaced thread-affine `Mutex` with an exclusive OS lock file (`FileShare.None` + `FileOptions.DeleteOnClose`) in `LayoutLockManager.cs`.
* **HTTP Retry & Proxy Safety:** Added safe `Uri.TryCreate` validation for custom proxy URLs and per-attempt `HttpRequestMessage` cloning in `ResilientHttpClientFactory.cs`.
