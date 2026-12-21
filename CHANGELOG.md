# Changelog

All notable changes to **VSLayout Studio** are documented in this file.
This project adheres to [Semantic Versioning 2.0.0](https://semver.org/).

## [0.10.0] - 2026-12-21

### Added
* **64-Bit .NET 10 (LTS) WPF Single-File Self-Contained Application** (`win-x64`, ReadyToRun) with sleek Dark/Light Fluent themes and left navigation rail.
* **Evergreen Bootstrapper Manager:** Auto-downloads latest `vs_enterprise.exe` (and Professional/Community/BuildTools) for VS 2022 (`17/release`, LTSC) and VS 2026 (`18/stable`, Insiders) with `ETag` smart-skip, 500 KB minimum size guard, and Windows `WinVerifyTrust` Authenticode verification.
* **Live Catalog & Drift Migration Resolver:** Fetches live `ChannelManifest.json` and SHA-256 verified `Catalog.json`; imports `Download.bat`, `VS_Components.txt`, `.vsconfig`, and `layout.json`; detects version-pinned, drifted, redundant, out-of-support, and removed IDs with 1-click auto-migration.
* **Pre-Flight Change & Disk Impact Preview:** Diffs local vs. live catalog packages, checks `< 80`-char path rule, disk headroom, UAC elevation, and blocking VS processes.
* **Two-Layer Cleanup:** Preserves pre-update `Catalog.json` snapshots in `.vslm-backups\old_catalogs\` alongside `Archive\<GUID>\Catalog.json` for resilient `--clean`, plus a multi-core Dry-Run Deep Orphan Audit.
* **Automatic Config Rollback Snapshots:** Timestamped backups of `layout.json`, `response.json`, `layout.vsconfig`, and `ChannelManifest.json` with 1-click restore.
* **Offline Client Deployment Kit Generator:** Generates `Offline-Install.cmd`, `Install-Certificates.ps1`, and synced `response.json` (`removeOos: true`).
* **Headless CLI Mode:** Full Task Scheduler / Patch Tuesday automation from the same single `.exe`.
* **Diagnostics & Support Bundle:** Official Microsoft exit-code decoder, `%TEMP%\dd_*.log` scanner, and 1-click `.zip` Support Bundle export.
* **Enterprise Proxy & Retry Resilience:** System/PAC proxy support, custom authenticated proxy, and exponential backoff with jitter.
* **Race-Condition-Free Concurrency & Test Suite:** Immutable snapshots, `LayoutLockManager` (`SemaphoreSlim` + named OS `Mutex`), `LatestWinsCoordinator`, `AtomicFileWriter`, deadlock-free `ProcessRunner`, and xUnit concurrency stress tests.
