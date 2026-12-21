# VSLayout Studio — Root-Cause Diagnosis & UI/Workflow Remediation Plan

> **Target Project:** `D:\SentinelLabs\VSLayoutStudio\`  
> **Reference Inputs:** `temp\Download.bat`, `temp\Visual Studio Downloader\VS_Layout_Manager.ps1`, `temp\Visual Studio Downloader\VS_Components.txt`, user screenshot  
> **Recommendation:** **Targeted Refactor (Keep `VSLayoutStudio.Core`, rebuild UI workflow & log pipeline)** — do **not** rewrite from scratch.

---

## 1. Root-Cause Diagnosis (Tool-Verified)

| # | Reported Issue | Exact Root Cause | Source File(s) |
|---|---|---|---|
| **01** | **Verbose, unreadable log + ugly white UI** | (a) `ProcessRunner.TailTempVsLogsAsync` forwards raw `dd_setup_*.log` lines verbatim (every `BEGIN:`/`END:`/`Download` line) with `source = Path.GetFileName(file)` (`dd_setup_20261221140427.log`).<br>(b) `MainWindow.xaml` prints `TimestampUtc` (`[08:35:08]`, UTC) + `[source]` (`[dd_setup_20261221140427.log]`) + raw message (which already contains `[5140:000c][2026-12-21T14:05:07]` local time). Result: ~70 chars of redundant noise per row.<br>(c) `ListBox`, `ListBoxItem`, `ScrollBar`, `ScrollViewer` have **no dark styles** in `Controls.xaml`, so WPF draws default bright-white scrollbars/chrome inside the dark terminal box.<br>(d) Long URLs clip horizontally with no wrapping, no level colors, no filter/clear/copy, and no `Summary` vs `Raw` toggle.<br>(e) `LastExitCodeBanner` stays stuck at `"No operations executed yet."` while the pipeline is actively running. | `src/VSLayoutStudio.Core/Operations/ProcessRunner.cs` (L105-162)<br>`src/VSLayoutStudio.UI/MainWindow.xaml` (L519-536)<br>`src/VSLayoutStudio.UI/Themes/Controls.xaml` |
| **02** | **Left rail shows Tab 1 selected while Tab 4 is rendered** | All 4 left-rail `RadioButton`s use `Click` handlers only, and Tab 0 has hardcoded `IsChecked="True"`. **None of them bind `IsChecked` to `SelectedNavIndex`.** When `MainViewModel` programmatically sets `SelectedNavIndex = 1` (import) or `SelectedNavIndex = 3` (run pipeline), the content pane switches while the sidebar stays stuck on Tab 0. | `src/VSLayoutStudio.UI/MainWindow.xaml` (L71-108)<br>`src/VSLayoutStudio.UI/MainWindow.xaml.cs` (L29-32)<br>`src/VSLayoutStudio.UI/ViewModels/MainViewModel.cs` (L473, L496, L553) |
| **03** | **Selecting a folder in Tab 1 updates nothing** | `BrowseLayout_Click` only sets `_viewModel.LayoutPath = dialog.FolderName`. The `LayoutPath` setter only calls `ValidatePathHealth()`. It **never** triggers a local `LayoutInspector.InspectAsync` scan. Startup also never runs a local scan. So top bar (`Local: Not scanned`) and all 4 KPI cards remain static until the user manually clicks `Refresh & Pre-Flight`. | `src/VSLayoutStudio.UI/MainWindow.xaml.cs` (L34-47)<br>`src/VSLayoutStudio.UI/ViewModels/MainViewModel.cs` (L194-204) |

### Additional Structural Gaps Found
- **Unstyled WPF controls in Dark Mode:** `ScrollBar`, `ListBox`, `ListBoxItem`, `ComboBox`, `CheckBox`, `DataGridCell` lack proper dark templates in `Controls.xaml`.
- **Cramped 4th tab:** `Console, Kit & Proxy` mixes 3 unrelated tasks (Live Execution Log, Offline Client Kit, Enterprise Proxy/Retry Settings) into one crowded screen.
- **No parity with Claude's clean action model:** Claude's `VS_Layout_Manager.ps1` gives 6 clear, direct actions (`Status`, `Check`, `Update`, `Clean`, `Verify`, `Fix`) with concise, human-readable one-line timestamped logs (`YYYY-MM-DD HH:mm:ss [LEVEL] message`).

---

## 2. Rewrite vs. Targeted Refactor Verdict

**Keep `VSLayoutStudio.Core` (do not rewrite from scratch):**
- `VSLayoutStudio.Core` already has solid concurrency primitives (`LayoutLockManager`, `AtomicFileWriter`, `LatestWinsCoordinator`), SHA-256 catalog fetching, Authenticode bootstrapper check, drift migration, rollback snapshots, orphan audit, offline kit generator, and **17/17 passing xUnit tests** on green CI (`10b0a76`).
- Rewriting it would re-introduce risk and waste time.

**Refactor the UI, Log Pipeline & ViewModel Workflow:**
- Clean, calm, dark-native WPF control templates (no white default scrollbars/dropdowns).
- Bind left-rail navigation cleanly to `SelectedNavIndex` with **5 clear views** instead of cramming 3 tools into Tab 4:
  1. **Overview & Update** — Layout folder (auto-scans on startup & folder change!), quick status cards, primary actions (`Update`, `Verify`, `Fix`, `Clean`) matching Claude's simple workflow.
  2. **Components & Drift** — Import `Download.bat` / `VS_Components.txt` / `.vsconfig`, see missing/pinned/drifted/redundant IDs at a glance, 1-click auto-migrate & export.
  3. **Cleanup & Rollback** — Pending archives (`--clean`), orphan audit (dry-run + confirm), config snapshots (1-click restore).
  4. **Activity Log** — Full-width, clean, readable dark terminal with concise parsed lines, local time, colored level badges, `Summary / Verbose` toggle, `Errors Only` filter, `Clear`, `Copy`, `Scan dd_* Logs`, `Support Bundle (.zip)`.
  5. **Kit & Settings** — Offline Deployment Kit generator, Enterprise Proxy & Retries, default paths & pipeline defaults.

---

## 3. Design Contract (Frontend UI Engineering)

- **Screen aesthetic:** Calm, flat obsidian dark theme (reduce noisy purple/cyan gradients; reserve accent solely for primary CTA and active nav indicator). Consistent 4px/8px spacing scale.
- **Typography:** Segoe UI Variable for UI, `Cascadia Mono / Consolas` 12px for log rows. Local timestamps (`HH:mm:ss`), never raw UTC in the UI.
- **Log line format (Summary mode — default):**
  - `14:05:07  INFO   Downloading: Microsoft.Net.4.8.SDK`
  - `14:05:09  OK     Layout updated to 17.14.x`
  - `14:05:10  WARN   Pinned ID will not roll forward: VC.14.44.17.14.x86.x64`
  - `14:05:12  ERROR  Exit code 5003 — retry or inspect dd_*.log`
- **Log line format (Raw/Verbose toggle):** Shows original untrimmed `dd_*.log` line for debugging.
- **State handling:** Every view has explicit Loading / Empty / Ready / Error states; `LastExitCodeBanner` switches to `"Running: <stage>..."` while active instead of `"No operations executed yet."`.
- **Keyboard & Accessibility:** All nav items, buttons, checkboxes, and log controls reachable via `Tab`; color is never the sole indicator of level (`INFO`/`OK`/`WARN`/`ERROR` text pills).

---

## 4. Phased Task Breakdown (Ordered Vertically)

### Phase 1: Fix the 3 Reported Bugs & Log Readability (High Impact, Small Scope)
- [ ] **Task 1 — Fix Left-Rail Navigation Binding (Issue #02)**
  - Add `EqualityToBoolConverter` (or `IndexToBoolConverter`) in `UiConverters.cs`.
  - Bind all sidebar `RadioButton.IsChecked` properties to `SelectedNavIndex` (`Mode=TwoWay`) and remove hardcoded `IsChecked="True"`.
  - *Acceptance:* Clicking any nav item OR programmatic jumps (`SelectedNavIndex = 1/3`) always highlights the exact matching rail item.
  - *Files:* `Converters/UiConverters.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`.
- [ ] **Task 2 — Auto-Inspect Local Layout on Startup & Folder Change (Issue #03)**
  - Add `InspectLocalLayoutAsync()` in `MainViewModel` (uses existing `LayoutInspector.InspectAsync` + `_snapshotService.ListSnapshots`, debounced with `_refreshCoordinator` / latest-wins).
  - Trigger automatically when `LayoutPath` changes to an existing directory (both Browse button and typing) and once on window load.
  - Do **not** block UI; keep online catalog fetch separate or non-blocking so local fields (`Local`, `Size`, `Archives`, `Free Disk`, `Bootstrapper`, `Edition`, `Preflight`) populate immediately.
  - *Acceptance:* Selecting `D:\Download\Visual` immediately updates top bar `Local:` version and all 4 KPI cards without clicking `Refresh & Pre-Flight`.
  - *Files:* `MainViewModel.cs`, `MainWindow.xaml.cs`.
- [ ] **Task 3 — Parse, Deduplicate & Humanize Live `dd_*.log` Stream (Issue #01 — Core)**
  - Add a clean `VsLogLineParser` helper inside `ProcessRunner.cs` (or `Operations/VsLogLineParser.cs`) that:
    - Strips `[PID:TID][ISO-timestamp]` prefix and extracts local timestamp.
    - Drops noisy `BEGIN:` duplicates and collapses `END: Downloading "<url>"` to concise `Downloaded <filename>` (or `Downloading <pkg>`).
    - Uses short source tags (`setup`, `update`, `clean`, `verify`) instead of `dd_setup_20261221140427.log`.
    - Flags `IsVerbose` on noisy lines so the UI shows clean summary lines by default.
  - Add unit tests in `VSLayoutStudio.Tests` covering real `dd_setup_*.log` lines (including the exact line format from the screenshot).
  - *Acceptance:* Log output has zero double timestamps, zero full `.log` filenames on every line, and zero raw thread IDs in Summary mode.
  - *Files:* `src/VSLayoutStudio.Core/Operations/ProcessRunner.cs`, `src/VSLayoutStudio.Core/Models/LayoutAndOperationModels.cs`, `tests/VSLayoutStudio.Tests/DiagnosticsAndCliTests.cs`.

### Checkpoint 1
- [ ] Build & xUnit tests pass in GitHub Actions (since `dotnet` SDK is not installed locally).
- [ ] All 3 reported bugs resolved and verified with a single-EXE build.

---

### Phase 2: Dark-Native WPF Styling & Clean Console UI (Issue #01 — Visual)
- [ ] **Task 4 — Style Dark ScrollBars, ListBox, ComboBox, CheckBox, DataGrid**
  - Add clean dark `ControlTemplate`s in `Themes/Controls.xaml` (and matching Light Theme tokens in `LightTheme.xaml`).
  - Eliminate all bright-white default Windows scrollbars and selection chrome.
  - *Files:* `Themes/Controls.xaml`, `Themes/DarkTheme.xaml`, `Themes/LightTheme.xaml`.
- [ ] **Task 5 — Rebuild Activity Log Console**
  - Full-width log area with wrapped message column, local `HH:mm:ss` timestamp, color-coded level pill (`INFO` / `OK` / `WARN` / `ERROR`), short source tag.
  - Toolbar: `Summary / Raw` toggle, `Errors Only` filter, search box, `Copy All`, `Clear`, `Scan dd_* Logs`, `Support Bundle (.zip)`.
  - Update status banner during execution (`"Running: <stage>..."`) instead of `"No operations executed yet."`.
  - Auto-scroll to latest line only when user is already at the bottom.
  - *Files:* `MainWindow.xaml`, `MainViewModel.cs`.

### Checkpoint 2
- [ ] Console looks crisp in both Dark and Light themes with zero white scrollbars or clipped text.

---

### Phase 3: Clean 5-Tab Workflow & Claude Parity
- [ ] **Task 6 — Split Tab 4 into `Activity Log` and `Kit & Settings`**
  - Tab 0: `Overview & Update` (auto-scanned layout status, direct action buttons: `Update`, `Verify`, `Fix`, `Clean`, `Refresh Online`).
  - Tab 1: `Components & Drift` (import `Download.bat` / `VS_Components.txt` / `.vsconfig`, clear pinned/missing/drifted badges, 1-click migrate).
  - Tab 2: `Cleanup & Rollback` (archives, dry-run orphan audit, snapshots).
  - Tab 3: `Activity Log` (full-width clean console + diagnostics).
  - Tab 4: `Kit & Settings` (offline kit generator, proxy & retries, defaults).
  - *Files:* `MainWindow.xaml`, `MainWindow.xaml.cs`, `MainViewModel.cs`.
- [ ] **Task 7 — Verify Against Real `Download.bat` & `VS_Components.txt`**
  - Add regression tests parsing `temp\Download.bat` and `temp\Visual Studio Downloader\VS_Components.txt` patterns (pinned `VC.14.44.17.14.x86.x64`, `Windows11SDK.26100`, duplicate `--add` entries, `#` comments).
  - *Files:* `tests/VSLayoutStudio.Tests/ParsingAndMigrationTests.cs`.

### Checkpoint 3 — Complete
- [ ] All xUnit tests pass & single-EXE published artifact succeeds in GitHub Actions.
- [ ] User visually verifies all 5 tabs and live log output on Windows.

---

## 5. Risks & Mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| No local `.NET 10` SDK on this machine | Med | Verify every phase via GitHub Actions (`build-win-x64`) and inspect compiler/test output directly. |
| Auto-scanning large `D:\Download\Visual` folder on UI thread | High | Run `LayoutInspector.InspectAsync` off the UI thread with cancellation via `_refreshCoordinator`; show lightweight `"Scanning..."` indicator. |
| WPF `ControlTemplate` drift between Dark and Light modes | Med | Reference only `{DynamicResource ...Brush}` tokens in `Controls.xaml`, never hardcoded hex colors. |

## 6. Open Questions
1. Do you want to proceed with **Targeted Refactor (Phases 1 → 2 → 3)** as planned, starting with Phase 1 (fixing all 3 bugs immediately)?
2. For `Log` lines during updates, should **Summary mode** (concise parsed lines, hiding `BEGIN:` / thread IDs / full filenames) be the default, with a toggle for **Raw**?
