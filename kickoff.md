# 🧰 VSLayoutStudio — Agent Kickoff Guide

![Project](https://img.shields.io/badge/Sentinel--Labs-VSLayoutStudio-0A66C2?style=flat-square)
![Status](https://img.shields.io/badge/Status-Active-brightgreen?style=flat-square)
![Stack](https://img.shields.io/badge/.NET-10%20WPF%20%7C%20CLI-blue?style=flat-square)

> [!IMPORTANT]
> Be 100% honest and transparent. Read the referenced files completely. Keep summaries concise, precise, and code-focused with zero filler.
>
> **Target Project:** `D:\SentinelLabs\VSLayoutStudio\` (Strict Boundary: All edits, code, and temp/staging files belong strictly inside this folder. Never touch or pollute `D:\SentinelLabs\` root).

## 📋 Mandatory First Actions

1. **Read Root Directive:** `D:\SentinelLabs\.agents\AGENTS.md`
2. **Read Project Guide:** `D:\SentinelLabs\VSLayoutStudio\kickoff.md`
3. **Read Project Documentation:** `D:\SentinelLabs\VSLayoutStudio\README.md` and `D:\SentinelLabs\VSLayoutStudio\CHANGELOG.md`
4. **Load Centralized Skills on Demand:** Look up and read matching skills under `D:\SentinelLabs\.agents\skills\` per `AGENTS.md` Rule 6 before authoring code.

## 🎯 Project Purpose & Architecture

Enterprise-grade, 64-bit Windows 10/11 `.exe` application (framework-dependent by default; optional `-SelfContained` build for air-gapped machines) (WPF GUI + Headless CLI) for creating, updating, pruning, verifying, and deploying Visual Studio Enterprise / Professional / Community / Build Tools offline layouts.

| Project Path (`VSLayoutStudio.sln`) | Responsibility |
|---|---|
| `src/VSLayoutStudio.Core/` | Concurrency (`AtomicFileWriter`, `LatestWinsCoordinator`, `LayoutLockManager`), live manifest & bootstrapper download (`BootstrapperService`, `ManifestService`, `ResilientHttpClientFactory`), parsing & drift migration (`BatchScriptParser`, `MigrationResolver`, `VsConfigSerializer`), and layout operations (`CliArgumentParser`, `ConfigSnapshotService`, `DiagnosticsService`, `LayoutInspector`, `LayoutPipelineService`, `OfflineDeploymentKitService`, `OrphanAuditorService`, `ProcessRunner`). |
| `src/VSLayoutStudio.UI/` | Dark/Light Fluent WPF interface (`MainWindow.xaml`, `MainViewModel.cs`) and headless CLI runner (`Program.cs`, `CliRunner.cs`). |
| `tests/VSLayoutStudio.Tests/` | xUnit tests covering concurrency/locking, diagnostics/CLI, and parsing/migration. |

## 🛡️ Guidelines

- **Enterprise Grade:** Exceed industry standards in architecture, strict separation between `VSLayoutStudio.Core` and `VSLayoutStudio.UI`/CLI, and deterministic layout mutation handling.
- **64-Bit & Race-Condition-Free Concurrency:** Strictly 64-bit (`win-x64`, .NET 10 LTS; ReadyToRun when `-SelfContained` is passed). Preserve immutable `CatalogSnapshot` swaps (`FrozenDictionary`/`ImmutableArray`), two-level `LayoutLockManager` (`SemaphoreSlim` + exclusive OS lock file), `LatestWinsCoordinator` monotonic sequence cancellation, `AtomicFileWriter` temp-then-move commits, and deadlock-free `ProcessRunner` async stdout/stderr draining into bounded `Channel<LogEntry>`.

### 🔒 Safety, Integrity & Backup Invariants

- **Evergreen Bootstrapper Verification:** Verify minimum binary size (`>= 500 KB`) and Windows Authenticode signature (`Microsoft Corporation` via `WinVerifyTrust` + `CryptQueryObject`) before running any downloaded bootstrapper.
- **Live Manifest Discovery (Zero Hardcoded IDs):** Query live `ChannelManifest.json` and SHA-256 verified `Catalog.json`; migrate version-pinned/drifted/out-of-support IDs safely instead of silently dropping them.
- **Pre-Mutation Rollback Snapshots:** Always preserve `layout.json`, `response.json`, `layout.vsconfig`, and `ChannelManifest.json` under `.vslm-backups\<timestamp>\` and retain obsolete `Catalog.json` files for safe `--clean`.
- **Dry-Run Before Purge:** Deep orphan cleanup must support dry-run preview and explicit confirmation before removing leftover package folders.
- **Path & Proxy Discipline:** Respect the `< 80`-character layout path rule, Windows system/PAC proxy, custom authenticated proxy, and retry with exponential backoff and jitter.

### 🏷️ Versioning & Build

- Single source of truth for version metadata is `D:\SentinelLabs\VSLayoutStudio\Directory.Build.props` (`VersionPrefix` / `Version` / `AssemblyVersion` / `FileVersion`).
- Keep `CHANGELOG.md` and `README.md` aligned when bumping versions; build and test via `build.ps1` (default Framework-Dependent output: `dist\VSLayoutStudio-v<version>-win-x64\VSLayoutStudio.exe`; pass `-SelfContained` for `dist\VSLayoutStudio-v<version>-win-x64-selfcontained\VSLayoutStudio.exe`).

### ⚙️ Workflow & Governance Rules

- **Temp Artifact Planning Mandate:** Never dump monolithic plans or multi-page logs in chat. Write comprehensive plans to `D:\SentinelLabs\VSLayoutStudio\temp\<task_name>_plan.md` and provide a concise summary with clickable file link in chat.
- **Approval Gate:** Announce natural language `WHAT`/`WHY` and wait for explicit user approval (`GO` / `Proceed` / `Approved`) before modifying files or executing commands.
- **Anti-Scope-Creep:** Complete the current approved task 100% before proposing or adding further improvements.
- **Requirement Traceability & Code Integrity:** Maintain 100% traceability for all requirements (never silently omit or drop). Locate and wire existing implementations without creating dummy wrappers. Clean up all stubs and never recreate deleted logic.
- **Workspace Containment & Tooling Hierarchy:** Reusable fleet tools belong in `D:\SentinelLabs\tools\`. VSLayoutStudio project-only tools belong in `D:\SentinelLabs\VSLayoutStudio\tools\`. All temporary orchestration scripts, one-off test harnesses, and staging logs MUST be staged strictly under `D:\SentinelLabs\VSLayoutStudio\temp\`.
- **Git Mutation Guardrail:** Zero `git commit`s, `push`es, or `reset`s without explicit per-occurrence user permission.
- **Response Discipline:** Concise, code-focused, zero drive-by refactoring, token-efficient. If critical ambiguity exists, ask for clarification immediately.

> [!CAUTION]
> **Non-Negotiable Precedence & Anti-Silent Decision Directive:** In case of any conflict or ambiguity between external skills (Matt Pocock, Addy Osmani) and the rules in `AGENTS.md` or `kickoff.md`, `AGENTS.md` and `kickoff.md` **STRICTLY OVER-RULE** the skills without exception. The agent is strictly prohibited from making silent or autonomous decisions. In case of any conflict, divergence, or doubt, the agent MUST stop and ask the user for explicit clarification. Scratch artifacts and plans must reside strictly in `<project>\temp\`, mutating Git actions require explicit approval (`GO`), and credentials must use `.astra`.

State readiness for VSLayoutStudio and await user instructions or explicit approval before modifying files or executing commands.
