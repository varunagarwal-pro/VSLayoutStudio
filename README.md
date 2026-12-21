<p align="center">
  <img src="assets/logo.png" alt="VSLayout Studio" width="96" height="96" />
</p>

<h1 align="center">VSLayout Studio</h1>

<p align="center">
  A single-file 64-bit Windows GUI and CLI tool for maintaining Visual Studio offline layouts without unbounded disk growth or broken component IDs.
</p>

<p align="center">
  <a href="CHANGELOG.md"><img src="https://img.shields.io/badge/version-0.10.0-4F46E5?style=flat-square" alt="Version 0.10.0" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0%20LTS%20(WPF%20x64)-0891B2?style=flat-square" alt=".NET 10 LTS WPF x64" />
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-33415C?style=flat-square" alt="Windows 10/11 x64" />
</p>

## Why this exists

Keeping an offline Visual Studio layout current over time usually runs into two recurring problems:

1. **The layout folder only ever grows.** Running an update downloads new packages into the layout, while older versions stay behind unless `--clean` is run against every archived `Catalog.json`. If an `Archive\<GUID>` folder is missing or a prior clean fails halfway through, old payloads sit on disk indefinitely.
2. **Hardcoded batch scripts break between releases.** Component and SDK IDs (`VC.14.xx`, `Windows11SDK.xxxxx`, retired packages) change across updates. Static `Download.bat` scripts start failing until you manually diff Microsoft's catalog and rewrite the arguments.

VSLayout Studio wraps the official Visual Studio bootstrapper workflow in a self-contained `.exe` that queries Microsoft's live channel manifests, migrates drifted component IDs before running updates, prunes obsolete packages, and ships a headless CLI mode for scheduled Patch Tuesday runs.

## What it does

- **Bootstrapper management:** Downloads the latest evergreen bootstrapper (`vs_enterprise.exe`, `vs_professional.exe`, `vs_community.exe`, or `vs_buildtools.exe`) for VS 2022 (`17/release`, LTSC) and VS 2026 (`18/stable`, Insiders). Uses `ETag` checks to skip redundant downloads, rejects truncated/captive-portal responses under 500 KB, and verifies the embedded Microsoft Authenticode signature via `WinVerifyTrust` and `CryptQueryObject`.
- **Live catalog discovery:** Reads `ChannelManifest.json` and the SHA-256 verified `Catalog.json` directly from Microsoft so workloads, component groups, components, and languages are never hardcoded.
- **Script import and drift migration:** Imports existing `Download.bat`, `VS_Components.txt` (with `#` comments), `.vsconfig`, and `layout.json` files. Flags version-pinned IDs, maps drifted IDs to their active successors, strips removed or out-of-support entries, and identifies sub-components already covered by selected workloads.
- **Pre-flight check:** Compares the local `Catalog.json` against the live catalog before downloading. Reports added, updated, and obsolete package counts, estimated download and reclaimable size, `< 80`-character path compliance, elevation status, free disk space, and running Visual Studio processes.
- **Two-stage cleanup:**
  - *Official `--clean`:* Backs up the current `Catalog.json` to `.vslm-backups\old_catalogs\` prior to each update and scans both `Archive\<GUID>\Catalog.json` and `old_catalogs\` when running `--clean`. Manifests are retained if `--clean` fails so it can be retried safely.
  - *Deep Orphan Audit:* Scans package directories in parallel against the active `Catalog.json` in dry-run mode and only deletes folders after explicit selection.
- **Config snapshots:** Saves timestamped copies of `layout.json`, `response.json`, `layout.vsconfig`, and `ChannelManifest.json` under `.vslm-backups\<timestamp>\` before every mutation, with one-click restore.
- **Offline client deployment kit:** Syncs `response.json` (with `removeOos: true`) and generates `Offline-Install.cmd` (`--noWeb --noUpdateInstaller --wait`) and `Install-Certificates.ps1` for air-gapped target machines.
- **Diagnostics and support bundle:** Decodes Visual Studio Installer exit codes (`0`, `740`, `3010`, `5003`, `5005`, `8004`, `8005`, `-1073720687`, etc.), scans `%TEMP%\dd_*.log`, and packages session logs, crash logs, layout metadata, and recent `dd_*.log` files into a single `.zip`.
- **Proxy and retry handling:** Supports Windows system/PAC proxies, custom authenticated proxies, and exponential backoff with jitter on transient HTTP failures.

## Building from source

Requires **Windows 10/11 (x64)** and the **[.NET 10 SDK (LTS)](https://dotnet.microsoft.com/download/dotnet/10.0)**.

```powershell
git clone https://github.com/varunagarwal-pro/VSLayoutStudio.git
cd VSLayoutStudio
.\build-single-exe.ps1
```

`build-single-exe.ps1` runs the xUnit test suite first, then publishes a **framework-dependent single-file** binary (~1 MB, requires the .NET 10 Desktop Runtime x64 on the target machine) alongside its SHA-256 checksum:

```text
dist\VSLayoutStudio-v0.10.0-win-x64\VSLayoutStudio.exe
dist\VSLayoutStudio-v0.10.0-win-x64\VSLayoutStudio.exe.sha256
```

For strictly air-gapped machines without the .NET 10 Desktop Runtime, pass `-SelfContained` to produce a standalone ~60 MB binary:

```powershell
.\build-single-exe.ps1 -SelfContained
```

To skip unit tests during local iteration:

```powershell
.\build-single-exe.ps1 -SkipTests
```

## Headless CLI mode

The same `VSLayoutStudio.exe` switches to headless console mode when CLI flags are passed, making it suitable for Windows Task Scheduler or CI runners.

Update, clean, verify, repair if needed, and refresh the offline client kit unattended:

```cmd
VSLayoutStudio.exe --layout "D:\Download\Visual" --auto-update --clean --verify --fix --generate-kit --silent
```

Import an existing `Download.bat` or `VS_Components.txt` and auto-migrate drifted IDs before updating:

```cmd
VSLayoutStudio.exe --layout "D:\Download\Visual" --import-bat "D:\Scripts\Download.bat" --auto-update --clean --silent
```

| Flag | Purpose |
| :--- | :--- |
| `--layout <dir>` | Target layout directory (must be under 80 characters). |
| `--channel <key>` | Channel key or ID (`auto`, `vs2026-stable`, `vs2022-release`, etc.). |
| `--edition <name>` | `Enterprise`, `Professional`, `Community`, or `BuildTools`. |
| `--import-bat <file>` | Import IDs from a `.bat`, `.cmd`, or `VS_Components.txt` file. |
| `--config <file>` | Use an existing `.vsconfig` file. |
| `--auto-update` | Refresh bootstrapper, snapshot config, and update the layout. |
| `--clean` | Run `--clean` across archived and saved pre-update catalogs. |
| `--verify` / `--fix` | Verify payload integrity and optionally redownload corrupt packages. |
| `--generate-kit` | Update `response.json` and regenerate offline install scripts. |
| `--silent` | Pass `--passive` to the Visual Studio bootstrapper. |

## Concurrency and file safety

| Component | Behavior |
| :--- | :--- |
| `CatalogSnapshot` | Immutable `FrozenDictionary` / `ImmutableArray` replaced atomically on refresh. |
| `LayoutLockManager` | Serializes mutations per normalized layout path with an in-process `SemaphoreSlim` and a cross-process exclusive OS lock file (`FileShare.None`, auto-released by the kernel on exit or crash). |
| `LatestWinsCoordinator` | Assigns a monotonic sequence number and cancels superseded refreshes so slower responses cannot overwrite newer state. |
| `AtomicFileWriter` | Writes to `<target>.<guid>.tmp`, flushes, runs optional validation, and replaces via `File.Move(..., overwrite: true)` with retry backoff. |
| `ProcessRunner` | Drains `stdout` and `stderr` concurrently into a bounded `Channel<LogEntry>` to prevent pipe deadlocks while tailing `%TEMP%\dd_*.log`. |

## Crash logs and troubleshooting

If the application encounters an unhandled startup or runtime error, it writes a full diagnostic report (runtime version, OS architecture, command-line arguments, and complete inner exception chain) to:

```text
%LOCALAPPDATA%\VSLayoutStudio\Logs\latest-crash.log
```

Timestamped archives (`crash-YYYYMMDD-HHmmss-fff.log`, keeping the 20 most recent) are stored in the same directory and are automatically included when exporting a Support Bundle from the Console tab.

## Repository layout

```text
VSLayoutStudio/
├── assets/                     # Logo PNG and multi-resolution Windows ICO
├── src/
│   ├── VSLayoutStudio.Core/    # Locking, manifests, bootstrapper, migration, pipeline, crash logger
│   └── VSLayoutStudio.UI/      # WPF desktop UI, Dark/Light themes, headless CLI entry point
├── tests/
│   └── VSLayoutStudio.Tests/   # xUnit tests for locking, parsing, migration, diagnostics, CLI
├── Directory.Build.props       # Single source of truth for version and compiler settings
└── build-single-exe.ps1        # Test + win-x64 single-EXE publish script
```
