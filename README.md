# 🚀 VSLayout Studio

[![Version](https://img.shields.io/badge/version-0.10.0-6366F1?style=flat-square)](CHANGELOG.md)
[![Framework](https://img.shields.io/badge/.NET-10.0%20LTS%20(WPF%20x64)-06B6D4?style=flat-square)](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/overview)
[![Architecture](https://img.shields.io/badge/architecture-64--bit%20Single%20EXE-10B981?style=flat-square)](#build-single-exe)
[![License](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-33415C?style=flat-square)](#)

> **VSLayout Studio** is a sleek, 64-bit, self-contained single-`.exe` Windows application (GUI + Headless CLI) for creating, updating, pruning, verifying, and deploying **Visual Studio Enterprise / Professional / Community / Build Tools** offline layouts without bloat or broken component IDs.

---

## ✨ Key Capabilities (v0.10.0)

* **🔄 Auto-Download & Verify `vs_enterprise.exe`:** Automatically fetches Microsoft's official evergreen bootstrapper (`aka.ms/vs/17/release/...` or `aka.ms/vs/18/stable/...`), skips redundant downloads via `ETag`/version comparison, validates minimum binary size (`>= 500 KB`), and verifies the Windows Authenticode signature (`Microsoft Corporation`) via `WinVerifyTrust`.
* **📡 Live Manifest Discovery (Zero Hardcoded IDs):** Queries Microsoft's live `ChannelManifest.json` → SHA-256 verified `Catalog.json` to index every current Workload, Component Group, Component, and Language in real time.
* **🧭 Import & Version-Drift Migration Resolver:** Imports legacy **`Download.bat`**, **`VS_Components.txt`** (with `#` comments), **`.vsconfig`**, or **`layout.json`**. Automatically flags version-pinned IDs (e.g., `VC.14.44.17.14.x86.x64`, `Windows11SDK.26100`), maps drifted IDs to their newest active successor, strips removed/out-of-support IDs, and identifies redundant sub-components.
* **📊 Pre-Flight Change & Disk Impact Preview:** Compares your local `Catalog.json` against the live online catalog before downloading—reporting added/updated/obsolete package counts, estimated download size, reclaimable space, `< 80`-character path compliance, elevation status, and running blocking processes.
* **🧹 Two-Layer Anti-Bloat Cleanup:**
  1. **Official Microsoft `--clean`:** Preserves pre-update `Catalog.json` snapshots in `.vslm-backups\old_catalogs\` *and* scans `Archive\<GUID>\Catalog.json`, running `--clean` across all obsolete catalogs and retaining manifests if a retry is needed.
  2. **Deep Orphan Audit (Dry-Run + Confirm):** Multi-core parallel scan of layout package folders cross-checked against active `Catalog.json` to locate and safely purge leftover directories.
* **🛡️ Automatic Config Rollback Snapshots:** Backs up `layout.json`, `response.json`, `layout.vsconfig`, and `ChannelManifest.json` into `.vslm-backups\<timestamp>\` before every mutation with 1-click rollback.
* **📦 Offline Client Deployment Kit Generator:** Syncs `response.json` (`removeOos: true`) and generates `Offline-Install.cmd` (`--noWeb --noUpdateInstaller --wait`) + `Install-Certificates.ps1` for air-gapped client machines.
* **🤖 Headless CLI Mode (Same `.exe`):** Run unattended on Patch Tuesday via Windows Task Scheduler.
* **🩺 `dd_*` Log Diagnostics & 1-Click Support Bundle:** Decodes every official Microsoft exit code (`0`, `740`, `3010`, `5003`, `5005`, `8004`, `8005`, `-1073720687`, etc.), scans `%TEMP%\dd_*.log`, and packages a sanitized `.zip` support bundle.
* **🌐 Enterprise Proxy & Retry Resilience:** Respects Windows system proxy / PAC, supports custom authenticated proxies, and uses exponential backoff with jitter.

---

## 🏗️ Concurrency & Race-Condition Safety

| Mechanism | Guarantee |
| :--- | :--- |
| **Immutable `CatalogSnapshot`** | Built with `FrozenDictionary` and `ImmutableArray`; swapped atomically—zero read/write races. |
| **Two-Level `LayoutLockManager`** | In-process `SemaphoreSlim(1, 1)` + cross-process named OS `Mutex` per normalized layout path. |
| **`LatestWinsCoordinator`** | Monotonic sequence token (`Interlocked.Increment`) + linked `CancellationTokenSource` cancels superseded refreshes so stale responses never overwrite newer UI state. |
| **`AtomicFileWriter`** | Writes to `<target>.<guid>.tmp`, flushes, validates, and commits via `File.Move(..., overwrite: true)`. |
| **Deadlock-Free `ProcessRunner`** | Concurrently drains `StandardOutput` and `StandardError` on separate async tasks into a bounded `Channel<LogEntry>` consumed by a throttled 80 ms UI batcher. |

---

## 🛠️ Build Single Self-Contained `.exe`

Prerequisites: **Windows 10/11 (x64)** with **[.NET 10 SDK (LTS)](https://dotnet.microsoft.com/download/dotnet/10.0)**.

```powershell
# Run tests + publish single self-contained 64-bit VSLayoutStudio.exe + SHA-256 checksum
.\build-single-exe.ps1
```

Output: `dist\VSLayoutStudio-v0.10.0-win-x64\VSLayoutStudio.exe` (zero runtime dependencies on target machines).

---

## 💻 Headless CLI / Task Scheduler Usage

```cmd
VSLayoutStudio.exe --layout "D:\Download\Visual" --auto-update --clean --verify --fix --generate-kit --silent
```

Import a legacy `Download.bat` or `VS_Components.txt` with automatic drift migration:

```cmd
VSLayoutStudio.exe --layout "D:\Download\Visual" --import-bat "D:\Scripts\Download.bat" --auto-update --clean --silent
```
