<p align="center">
  <img src="assets/logo.png" width="84" alt="VSLayout Studio logo" />
</p>

<h1 align="center">VSLayout Studio</h1>

<p align="center">
  A Windows desktop GUI (and optional CLI) for keeping Visual Studio offline layouts updated, clean, and easy to manage.
</p>

<p align="center">
  <a href="https://github.com/varunagarwal-pro/VSLayoutStudio/releases/latest"><img src="https://img.shields.io/github/v/release/varunagarwal-pro/VSLayoutStudio?style=flat-square&color=4F46E5" alt="Latest release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-10B981?style=flat-square" alt="Apache License 2.0" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0%20LTS%20(WPF%20x64)-0891B2?style=flat-square" alt=".NET 10 LTS WPF x64" />
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-33415C?style=flat-square" alt="Windows 10/11 x64" />
</p>

## Why I built this

If you keep an offline copy of Visual Studio around for multiple machines, reinstalling Windows, or slow/restricted connections, you quickly run into two frustrations:

1. **The folder just keeps growing.** Every time you update a layout, new package versions get downloaded next to the old ones. Microsoft's `--clean` flag works, but only if you point it at the right old `Catalog.json` files inside `Archive\<GUID>\`. Miss one, delete an archive folder too early, or have a run fail halfway through, and gigabytes of old files stay sitting on disk.
2. **The CLI is easy to get wrong.** Long `vs_enterprise.exe --layout ... --add ...` batch scripts are hard to read and break whenever Microsoft renames a component ID, pins a C++ toolset (`VC.14.xx`), or retires an SDK. Remembering which flags belong to an update vs. a clean vs. a verify vs. a repair gets overwhelming fast.

VSLayout Studio puts all of those options into a single Windows GUI so you can see what you have, what will change, which components are outdated or redundant, and what gets cleaned up—without babysitting a fragile `.bat` file. If you still want to schedule unattended updates (for example on Patch Tuesday), the same `.exe` also supports a headless CLI mode.

## What's inside the GUI

The app is split into five focused tabs:

- **Dashboard**
  - Auto-scans your layout folder on startup and whenever you pick or type a new path, updating local version, edition, channel, disk usage, pending archives, free space, and bootstrapper status immediately.
  - Warns about paths of 80 characters or longer (Microsoft's limit), missing Administrator elevation, low disk space, and running Visual Studio processes.
  - Direct buttons for **Update Layout**, **Refresh Online**, **Verify**, **Fix**, and **Clean**, plus toggles for every pipeline option (including refreshing the bootstrapper and generating the offline kit).
  - Includes a collapsible **Command-Line Preview** so you can inspect or copy the exact `vs_enterprise.exe` command before running it.
- **Components & Drift**
  - Queries Microsoft's live `ChannelManifest.json` and SHA-256 verified `Catalog.json` directly—no hardcoded workload or component lists.
  - Imports existing `Download.bat`, `VS_Components.txt` (with `#` comments), `.vsconfig`, or `layout.json` files. If you're offline when importing, your IDs are still preserved so you can inspect or export them later.
  - Flags version-pinned IDs, drifted IDs with suggested replacements, out-of-support/removed IDs, and redundant sub-components already covered by selected workloads, with a one-click auto-migrate button.
  - Includes a **Languages** selector bar and `.vsconfig` import/export.
- **Cleanup & Rollback**
  - Runs official Microsoft `--clean` against both `Archive\<GUID>\Catalog.json` and pre-update catalog copies saved in `.vslm-backups\old_catalogs\`. If a clean fails, the manifests stay on disk so you can retry safely.
  - Includes a parallel dry-run **Deep Orphan Audit** that compares package folders against the active `Catalog.json` and only deletes folders you explicitly select.
  - Saves timestamped snapshots of `layout.json`, `response.json`, `layout.vsconfig`, and `ChannelManifest.json` before mutations so you can roll back with one click.
- **Activity Log**
  - Reads Visual Studio's `%TEMP%\dd_*.log` files in real time and cleans them up into readable lines (local timestamp, level tag, short source name like `setup`/`clean`/`verify`, and wrapped message—no repeated thread IDs or full `.log` filenames on every line).
  - Toggle between clean **Summary** view and **Raw VS Log**, filter to **Errors/Warnings** or search text, copy or clear output, scan recent `dd_*.log` files (deduplicated), and export a redacted `.zip` support bundle.
  - Decodes common Visual Studio Installer exit codes—including `740`, `1603` (missing/corrupt payloads such as `productarch=arm64` on `x64`-only layouts), `3010`, `5003`, `5005`, `8004`, `8005`, and `-1073720687`.
- **Kit & Settings**
  - Generates an offline client deployment kit (`Offline-Install.cmd` with `--noWeb --noUpdateInstaller --wait`, `Install-Certificates.ps1`, and a synced `response.json` with `removeOos: true`).
  - Supports Windows system/PAC proxies, custom authenticated proxies (username and password), and configurable HTTP retries. Layout, channel, edition, language, and pipeline preferences auto-save on exit.

It also verifies downloaded bootstrappers (`vs_enterprise.exe`, `vs_professional.exe`, `vs_community.exe`, `vs_buildtools.exe`) for both VS 2022 (`17/release`, LTSC) and VS 2026 (`18/stable`, Insiders): `ETag` checks avoid redundant downloads, anything under 500 KB is rejected, and the embedded Microsoft Authenticode signature is verified via `WinVerifyTrust` and `CryptQueryObject`.

## Download or build

### Pre-built release

Grab the latest Windows x64 build from the [Releases](https://github.com/varunagarwal-pro/VSLayoutStudio/releases/latest) page. The default build requires the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) (~1 MB executable).

### Build from source

Requires **Windows 10/11 (x64)** and the **[.NET 10 SDK (LTS)](https://dotnet.microsoft.com/download/dotnet/10.0)**.

```powershell
git clone https://github.com/varunagarwal-pro/VSLayoutStudio.git
cd VSLayoutStudio
.\build.ps1
```

`build.ps1` runs the xUnit test suite and outputs the executable and SHA-256 checksum to:

```text
dist\VSLayoutStudio-v0.14.2-win-x64\VSLayoutStudio.exe
dist\VSLayoutStudio-v0.14.2-win-x64\VSLayoutStudio.exe.sha256
dist\VSLayoutStudio-v0.14.2-win-x64\LICENSE
```

To bundle the .NET 10 runtime for air-gapped machines (~60 MB):

```powershell
.\build.ps1 -SelfContained
```

To skip tests while iterating locally:

```powershell
.\build.ps1 -SkipTests
```

## Headless CLI mode

Pass CLI flags to `VSLayoutStudio.exe` to run unattended (useful for Windows Task Scheduler or scripts):

```cmd
VSLayoutStudio.exe --layout "D:\Download\Visual" --auto-update --clean --verify --fix --generate-kit --silent
```

Import a legacy `Download.bat` or `VS_Components.txt`, migrate drifted IDs, update, and clean:

```cmd
VSLayoutStudio.exe --layout "D:\Download\Visual" --import-bat "D:\Scripts\Download.bat" --auto-update --clean --silent
```

| Flag | What it does |
| :--- | :--- |
| `--layout <dir>` | Target layout folder (must be under 80 characters). |
| `--channel <key>` | Channel key or ID (`auto`, `vs2026-stable`, `vs2022-release`, etc.). |
| `--edition <name>` | `Enterprise`, `Professional`, `Community`, or `BuildTools`. |
| `--import-bat <file>` | Import IDs from a `.bat`, `.cmd`, or `VS_Components.txt` file. |
| `--config <file>` | Use an existing `.vsconfig` file. |
| `--auto-update` | Refresh bootstrapper, snapshot config, and update the layout. |
| `--clean` | Run `--clean` across archived and saved pre-update catalogs. |
| `--verify` / `--fix` | Verify payload integrity and optionally redownload corrupt packages. |
| `--generate-kit` | Update `response.json` and regenerate offline install scripts. |
| `--silent` | Pass `--passive` to the Visual Studio bootstrapper. |

## Under the hood (concurrency & file safety)

| Component | What it guarantees |
| :--- | :--- |
| `CatalogSnapshot` | Immutable `FrozenDictionary` / `ImmutableArray` swapped atomically on refresh. |
| `LayoutLockManager` | Serializes writes per normalized layout path with an in-process `SemaphoreSlim` and a cross-process OS lock file (`FileShare.None`). |
| `LatestWinsCoordinator` | Cancels superseded refreshes using a monotonic sequence token so stale results never overwrite newer UI state. |
| `AtomicFileWriter` | Writes to a temp sibling file, flushes, validates, and replaces via `File.Move(..., overwrite: true)` with per-path locking and retry backoff on Windows. |
| `ProcessRunner` & `VsLogLineParser` | Drains `stdout` and `stderr` concurrently into a bounded `Channel<LogEntry>` (no pipe deadlocks) while turning `dd_*.log` chatter into concise entries. |

## Troubleshooting & crash logs

If an unhandled startup or runtime error happens, a full report (runtime version, OS architecture, command-line arguments, and inner exceptions) is saved to:

```text
%LOCALAPPDATA%\VSLayoutStudio\Logs\latest-crash.log
```

The 20 most recent timestamped crash logs (`crash-YYYYMMDD-HHmmss-fff.log`) are kept in the same folder and included automatically when you export a Support Bundle from the **Activity Log** tab.

Note on `--verify` exit code `1603`: if you maintain an `x64`-only layout, running `vs_enterprise.exe --verify` without scoping can report missing `productarch=arm64` payloads and exit with `1603`. Check the matching `%TEMP%\dd_setup_*.log` for `Skipping layout with missing or corrupt payload` to confirm.

## Project layout

```text
VSLayoutStudio/
├── assets/                     # App logo and Windows icon
├── src/
│   ├── VSLayoutStudio.Core/    # Locking, manifests, bootstrapper, parser, pipeline, diagnostics
│   └── VSLayoutStudio.UI/      # WPF 5-tab GUI, Dark/Light themes, headless CLI entry point
├── tests/
│   └── VSLayoutStudio.Tests/   # xUnit tests (locking, parsing, migration, log parser, diagnostics)
├── Directory.Build.props       # Version metadata and compiler settings
├── LICENSE                     # Apache License 2.0 (bundled beside VSLayoutStudio.exe)
└── build.ps1                   # Test and win-x64 publish script
```

## Author & License

Created and maintained by **Varun Agarwal** ([@varunagarwal-pro](https://github.com/varunagarwal-pro)) — Sentinel Labs.

Licensed under the [Apache License 2.0](LICENSE). The full license text is included alongside `VSLayoutStudio.exe` in every release package.

## Code Signing Policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

See [`CODE_SIGNING_POLICY.md`](CODE_SIGNING_POLICY.md) for the list of signed artifacts, team roles (`@varunagarwal-pro`), key protection, and privacy statement.
