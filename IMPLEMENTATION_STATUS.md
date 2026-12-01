# Implementation status — System Guardian
Active PR: #2 (arena/e938817d-windows-optimizer).
Baseline 0e706d76: Core tests, static analysis, CodeQL and every C# build passed. Pester failed; installer skipped. See CI run 46250309092.
## Current increment (unverified until fresh CI)
- Correct invalid PowerShell manifest key; run Pester with explicit configuration, no early process exit, structured XML and fail-closed result.
- Disable destructive PowerShell cleanup and elevated broker entry point. UI recommendations and recovery are advisory; no false completion.
- Canonical unsigned audit-only installer, per-user/no elevation, self-contained app and CLI. Mandatory installer existence and disposable-runner install/audit/recommend/uninstall smoke test. No automatic deletion of user data on uninstall.
- Remove PR-comment write requests; rely on logs/artifacts. No automatic release publication.
## Remaining release blockers
- Fresh CI and installation evidence; interactive WPF test on clean Windows; actual target hardware and resource budgets.
- Background automation, real emergency stop across processes, authenticated broker, verified inverse operations and rollback, safe cleanup, performance profiles, hardware telemetry, signed update chain.
- Do not present the preview as a full optimizer or signed stable product. No physical laptop changes authorized by this repository work.

## Runtime usability increment (pending CI)
- Use actual guardian.exe assembly name; corrected PowerShell environment variable syntax in build script.
- Initialize SQLite before app/CLI/service operations; keep window reference alive.
- Safe Windows Settings shortcuts for storage, startup, apps, power, updates and security.
- Scan on worker thread; live sampling limited to metrics, non-overlapping, every 15 seconds; unavailable readings labeled instead of claiming zero or normal thermals.
- The preview does not have an emergency-stop button because it does not ship an execution engine.

## Optional scheduled audit (pending CI)
- Current-user Task Scheduler task, exact executable and principal verification, no replacement of conflicting tasks, limited privilege, no wake or battery work. Hourly idle audit retains only latest CPU/RAM report locally. Dashboard enable/disable/status controls. Uninstall removes the owned task. Disposable-runner smoke checks registration, audit, status, removal and uninstall.
- Dashboard shows observed startup entries and largest memory working sets without declaring apps unnecessary.
- Pester 13/13 passed on 515ef67 (run 46252342352); installer there failed due to malformed environment-variable syntax, fixed in acd1eee. All C# builds and Core tests pass on acd1eee (run 46252542040, packaging pending at this writing).

## Confirmed evidence at cce469a
- CI 46252877418 and CodeQL 46252877426 both passed. 33 Core + 13 Pester tests, all C# builds, actual Setup.exe, installation, CLI audit/recommend, scheduled task creation/ownership, local audit, removal, re-registration and uninstall cleanup verified on hosted Windows. Artifact 15306368626.
## v0.3 manual cleanup increment (pending fresh CI)
- Real, individually approved temporary-file cleanup with Windows handle-based identity, final-path and deletion checks, strict fixed NTFS top-level scope, 14-day retention, no hard links or reparse points, no active/locked files, no elevation. Irreversible and never scheduled; approval and result logged locally.
- Independent Windows integration tests for selection, no consent, changed/locked files, hard links and read-only files, forged/stale previews. No test deletes real user data.
- One CI gate for manual preview builds; aligned preview version; README distinguishes shipped features from design intent.
- Full autonomous optimizer, rollback, signed updates, interactive physical hardware and performance validation remain incomplete.

## Runtime and recommendation hardening (pending fresh CI)
- Smoke test now launches installed WinUI and checks a responsive main window; validates clean exit and preservation of local report on uninstall. Task removal is independent of SQLite and stops only its own registered running task.
- CPU and RAM advice uses measured evidence, unknown process CPU is null, battery charge/AC status uses GetSystemPowerStatus. Startup inventory without impact is review-only; matching names alone cannot justify uninstallation. Add regression tests for pressure, unmeasured startup and same-size replacement after cleanup preview.
- Remove misleading recovery/retention controls and duplicate startup navigation. Current preview still requires physical interactive and resource validation; no signing certificate.

## v0.4 desktop recovery (pending CI)
- 3a33910: installed WinUI crashes with 0xc000027b; do not distribute that build or assume earlier package GUI works. Replaced canonical installer front end with native WPF while preserving old source and CI compilation. WPF integrates existing scan/recommendation/selected cleanup and opt-in scheduled audit. Same application ID and install paths for upgrade. Retain mandatory actual installed-window launch smoke test.
- Personal unsigned package authorized by owner; no signing gate, no security bypass. No automated third-party disabling, and no performance improvement claim without measurements.

## Low overhead measurements (pending CI)
- Replace the repeated WMI/performance counter metrics collection with GetSystemTimes + GlobalMemoryStatusEx, 500ms sampling, explicit unknown values. No process enumeration on periodic samples. Add Windows native integration tests and installed CLI benchmark reporting CPU time and working set. Desktop timer stops on close, defers when minimized, no resident service. Hardware/speedup claims require target measurements.

## Reversible power-plan controls (pending CI)
- Explicit user confirmation for existing Balanced/High Performance plans via supported Windows power APIs. AC status required for High Performance. Durable prior-plan record before mutation, verified readback, no overwrite of an externally changed active plan, no creation or modification of plan internals. Restore is manual and separately confirmed. Restore before uninstall; journal remains local. Tests exercise recovery/conflict/failure using isolated fake backend and native read-only API on CI. No physical power/thermal or speedup claim.

## Hardware and process evidence
- On-demand per-process CPU delta with process start-time identity, normalized to machine CPU capacity, unknown for unavailable samples. No process throttling or termination.
- Optional NVIDIA query from known driver paths only, fixed read-only arguments, timeout, no shell/PATH/download/persistent GPU polling. Parser tests do not substitute for RTX hardware validation. CPU temperature and SSD SMART remain unavailable.
- Confirmed WPF 1c15cbb CI 46257228976 and CodeQL 46257228978 passed, installed main window responsive. Native metrics ddf884c CI 46257323683 passed, 5-sample collector on 4-logical-CPU hosted runner: 2513 ms wall, 15.625 ms process CPU, 0.1554% machine CPU average, 26.64 MiB working set. Not a target laptop benchmark.

## Windowless scheduled advisor (pending CI)
- New WinExe worker shares task ownership policy. Existing legacy task remains supported; disable and enable once to migrate. New tasks use worker, no console flash; uninstall still verifies exact path/principal before removal.
- Atomic bounded local report (up to 48 samples over 7 days), CPU/RAM/system-drive free space with advisory recommendations on repeated high samples. No automatic deletion or app changes. Tests check history bounds, unknown readings and actual installed worker path/report.
- 0dbce52 CI 46257500722 and CodeQL 46257500724 passed including 14 Windows integration tests, 13 Pester, installed UI launch, read-only power status and installer lifecycle. Real machine power changes remain unverified.

## Quality gate coverage
- cc929ce CI 46257856538 and CodeQL 46257856543 passed: 35 Core, 17 Windows and 13 Pester tests (65 total), installed WPF launch, uninstall and task lifecycle. GPU CSV parsing tested; physical NVIDIA hardware not available on CI.
- CodeQL previously excluded UI; now explicitly compiles shipped WPF and worker during extraction. Add WPF, worker and Windows test projects to solution. Prevent closing desktop during confirmed operations. New full CI required.
- Owner permits unsigned personal distribution; checksum verification remains. No automatic third-party app/service changes, no general rollback, no verified target speedup or unattended destructive operations.

## v0.5 startup recovery (pending CI)
- Verified 0a6b797 CI 46258313952 and expanded CodeQL 46258313878: 35 Core + 19 Windows + 13 Pester, installed UI/worker and uninstall passed. Artifact 15308529004.
- Current-user Run inventory and individual opt-in removal/restore for exact standard Spotify/Steam REG_SZ commands only; no arbitrary registry paths or services. Durable original value, readback, external conflict checks. No automatic startup mutation. Registry read/check/write is not atomic against external programs; this limitation is documented. Tests use fake backend; installed smoke reads real inventory only. No changes to owner laptop.

## Upgrade validation
- Added mandatory CI upgrade from source-pinned verified 0.4.2 (not an expiring historical artifact). Install old package, enable its task, produce local report, install new package in same path, check newer file version, unchanged report, owned task path, worker append and clean uninstall. Verify current package SHA-256 before testing. Current CI pending. Installer artifact retention 30 days; no stable release published.
- Startup allowlist accepts only quoted exact known commands; unknown variants are review-only. No arbitrary registry mutation or shell execution.

## Durable distribution
- Manual Release preview workflow now requires all CI and upgrade jobs, exact main-commit CodeQL success, exact package checksum, unique non-overwriting prerelease tag; release write permission isolated to manual publish job on main. The owner accepts unsigned builds. No stable release is claimed, no workflow has been dispatched, and main has not been merged in this increment.

## v0.5.1 integrated daily review (pending CI)
- Verified 980904b CI 46261612771 (including actual 0.4.2 -> 0.5.0 upgrade preserving schedule and prior report), CodeQL 46261612702 succeeded. Artifact 15310238143.
- Smart review combines measured CPU/RAM, drive space, bounded temp eligibility, supported startup and recovery status without mutation. New desktop history table and searchable observed installed-app inventory; no fabricated usage or removal recommendations. CLI and installer smoke exercise integrated review; regression tests cover unknown measurements, pressure and recovery priority. No auto-deletion or service changes.

## Personal distribution gate
- New main-only workflow_run publisher accepts CI and CodeQL successful push runs from this repository and exact current main SHA. It downloads only the matching CI artifact; validates the SHA-256; publishes one immutable prerelease with EXE, checksum, and evidence links. It does not execute artifacts or check out code in the write-enabled job. No publication from PRs; no signed or stable claim. A successful CI run is not proof of no CodeQL findings or physical compatibility.
- Publication requires merge after exact head checks, plus successful main CI and CodeQL. No direct GitHub release creation/dispatch connector is available in the current session.

## v0.5.2 individually approved deferred maintenance (pending CI)
- Explicit opt-in, one-time approval of at most 20 exact Temp candidates, 24h expiry, verified fresh preview/root/identity, low measured CPU/RAM, AC and at least 10 minutes input idle, known critical-workload guard, rechecked before each deletion. No wildcard or generalized background deletion. Durable consume before any operation; no retry after interruption; local receipt. Worker BelowNormal priority. Disable/uninstall cancels pending approval before task removal. Tests cover restart, guard/cancel, changed files, one-shot and unknown resources. Physical idle/AC and workload detection remain unverified; guard is conservative heuristic, not proof of all workloads. Same-user local file records are not an isolation boundary. No automatic service or application changes.

## Deferred safety closure
- Guard now refreshes actual CPU/RAM, AC/idle and owned-task status immediately before the operation and before each file; guard failure stops all remaining files in the batch. Disable removes the owned task before cancelling approval; no unowned task is modified. Receipt includes unmatched approved entries. Added expiry and interrupted-claim regression tests. Final head still requires exact CI and CodeQL; no production hardware validation or broad autonomous optimization claim.

## 0.6.0 intelligence increment (pending CI)
Native memory attribution and bounded disk/project scan, WPF tabs, CLI and fixture tests, installed smoke verification. No personal file mutation; old timestamps do not establish disuse. Memory is a snapshot, not a leak diagnosis. Logical sizes are not exact occupied bytes. Existing scheduled audit retained. 0.5.2 main public release remains available.

Active monitoring increment: explicit opt-in 15-minute AC-only non-idle task mode (existing idle mode retained). Latest memory attribution persisted only on high measured RAM; no process changes or auto RAM flush. Installed smoke verifies task settings. All changes pending CI; exact hardware cause remains unknown until actual report is collected.

Disk review: distinguish cache/build-like folder names (including node_modules, virtual environments, media caches) from projects; list observed sizes and partial coverage only. No automatic removal. Upgrade test pinned to the actual installed public 0.5.2 release commit. Pending exact CI and CodeQL.

CI 46295990181: four xUnit theory inputs used Int32 for nullable Double; corrected explicit double literals, no product-logic bypass. Updated active-task enable to avoid editing stale task object after registration. Re-run all gates.

## 0.6.1 maintenance polish (pending CI)
0.6.0 CI 46296156908 and CodeQL 46296156895 passed, 90 tests and actual in-place 0.5.2 -> 0.6.0 upgrade; merged c013d9d. Add fair sibling scan budget and optional 3-minute deep read-only scan, exclude nested generated dependencies from project attribution, bounded local pressure history and verified mode switch without removing task. Upgrade test pinned to 0.6.0. No automatic personal project deletion, service mutation or claimed physical performance gain.

Maintenance evidence: manual approved temp cleanup records actual observed free-space delta on the same volume separately from verified logical bytes removed. Negative/unavailable deltas retained honestly. Added regression tests and guidance for supported Windows Storage Sense instead of broad automatic deletion. No claim of physical allocation or performance improvement.

## 0.6.2 guarded recurring Temp policy (pending CI)
0.6.1 exact CI 46300048343 passed, including 0.6.0 -> 0.6.1 upgrade. Merged c98a8be. Add optional 14-day, default-off policy with explicit category consent, maximum 10 files/128 MiB per 24h, age >60 days for creation and modification, same low-space system volume, live AC/idle/workload guard and exact handle revalidation. Durable consumed attempt, interruption blocks replay, disable/uninstall revokes. Isolated tests only; actual user files untouched. New full CI required; no automatic project deletion or general app/service optimization claim.

## Engineering audit & correctness fixes (this increment)
Read-through of the full repository (architecture, core, platform adapter, privilege
broker, recovery, persistence, UI/CLI/Service/Worker, installer, docs). The codebase is
safety-first and honestly scoped: forbidden operations, protected components, journaled
mutations, handle-verified temp deletion, and metrics tagged with confidence are real and
enforced. No fabricated metrics, no fake success. Two concrete defects were fixed:

1. **RecoveryEngine.UndoAsync falsely reported success.** It marked the rollback
   `Applied = true` and returned `Ok("Rollback applied.")` while performing **no reversal**
   (no verified inverse-operation mechanism exists yet). The UI's Recovery Center already
   stated "execution unavailable, no changes made," so the core contradicted the UI. Fixed:
   `UndoAsync` now records the request (`UndoRequestedAt`), never claims the system state was
   reversed, and returns an explicit message pointing to the OS restore point captured at
   registration (if any) plus manual recovery. Added `RollbackRecord.UndoRequestedAt`.
   Updated `RecoveryEngineTests.Undo_marks_record_applied` → `Undo_records_request_without_claiming_reversal`.
2. **WindowsPlatformAdapter.CollectDisksAsync dead code.** It computed `freePct`/`freeGb` from
   the WMI Size/FreeSpace and then discarded them (`_ = freePct; _ = freeGb;`). `DiskInfo` has
   no free-percent field (the UI derives it from TotalBytes/FreeBytes, and StorageWasteRule uses
   bytes), so the computation was dead. Removed; free percentage remains derived downstream.

### Honest limitations of this increment
- Verified only by static read-through and CI (compilation + Core unit tests + Windows
  integration tests + Pester on `windows-latest`). The agent could NOT be built, run, or
  exercised on physical hardware in this Linux sandbox: there is no .NET SDK, no PowerShell,
  and no Windows runtime here. Runtime/UI/hardware behavior (RTX 4060 GPU, power plans,
  installer, interactive desktop UI) therefore remains **unverified by execution** and is not
  claimed as tested.
- Genuinely incomplete areas (unchanged, still documented as such): verified inverse
  operations / general app-service rollback, authenticated broker caller identity, broad
  autonomous optimization, external AI control, and signed update chain. These need Windows
  hardware + design work and were intentionally not faked.
- No new features were added beyond the two fixes above; the manifesto's full product
  transformation is out of scope for an unverifiable environment and was not simulated.

## 0.6.3 journaled Recovery Engine with verified inverse executors (PR CI green)
Priority 1 delivered: safety-gated, journaled execution with real read-back-verified inverse operations. `ExecuteJournaledAsync` gates in order (safety policy → registered executor → before-state capture → OS restore point + durable record + journal → apply → after-state read-back verify → best-effort auto-rollback with honest Failed detail) and refuses anything without a verified inverse; undo re-gates safety, detects external changes as Conflict instead of overwriting, treats an already-original state as idempotent success, and only claims Reverted after read-back. New `TransactionState` lifecycle on `RollbackRecord` (Registered=0 default, new columns are JSON-round-trip only — no DB migration) and a hash-chained `TransactionJournal` (JSONL, rotation to .prev, chain verification via `guardian recovery-verify`).

Four Windows executors with two-phase validate-before-mutate apply: `DisableStartupItem` (HKCU/HKLM × Run/RunOnce, exact kind+raw-data restore, protected-name and unsupported-kind refusal before any delete), `SetPowerPlan` (only the two existing standard plans, GUID read-back), `ThrottleProcess` (BelowNormal with start-tick guard so reused pids are never touched), `DisableScheduledTask` (fresh GetTask read-back; built-in `\Microsoft\` paths refused by both the safety policy tokenized name-list split and the executor). Broker honesty: `OperationCatalog.DeclaredReversibility` is authoritative and step 4b rejects any plan that misdeclares it (uninstall/restore-point can never claim Automatic).

Wiring: WPF Recovery tab (journaled power/startup apply, undo with conflict/idempotent messaging), CLI `recovery-list|undo|verify`, WinUI Recovery Center undo button, DI composition (Core journal/registry/engine + 4 Windows executors). Tests: 12 Core journey facts (happy path, apply/verify failure and rollback, conflict, idempotent undo, safety/executor/approval/elevation refusals, legacy intent-only path), 5 journal facts (tamper, drop, rotation, restart), 4 new safety facts (semicolon/comma lists, `\Microsoft\` paths, user protection lists), 7 Windows executor facts including a real temp scheduled-task roundtrip in its own folder. Pending exact CI and CodeQL; no local SDK, so nothing here has been executed outside GitHub Actions, and no claim of hardware validation.

CI evidence for 0.6.3 (PR #27 head aec9295): Windows build + Pester 46491939909 passed in 4m38s (all projects with TreatWarningsAsErrors, Windows executor tests incl. real scheduled-task roundtrip, Pester, Setup.exe, disposable-runner install/audit smoke), Core unit tests 46491939909 passed, Static analysis passed, CodeQL 46491940346 passed, upgrade test passed. Two compile-gate fixes were required before green: CS0161 in PowerPlanExecutor (missing Task returns) and xUnit2014 (Assert.ThrowsAsync for Task-returning calls).

## Phase 2 — Security & reliability: authenticated broker, crash consistency, restart recovery (PR CI green)
Intelligent System Guardian Finalization, Phase 2. Everything below is implemented with tests; verification is Windows CI only (no local SDK).

**Privilege broker hardening (identity is never the shared secret alone).** Explicit pipe DACL (installing user + Administrators + LocalSystem; no Everyone). Per-connection caller identity from the connecting process — live pid, not the broker itself, same logon session, same user SID (OpenProcess/OpenProcessToken/GetTokenInformation → SecurityIdentifier), image path under the broker's own installation directory — all fail-closed, details logged, client sees only "Caller not authorized." Request pipeline: 64 KB frame cap before allocation → signature (now covering a new signed `ValidateOnly` bit) → ±5 min timestamp skew → nonce replay with age-based retention (never a blind clear) → allow-list → catalog-authoritative reversibility honesty → parameter bounds (lengths, control chars, pid parse, `\Microsoft\` task guard, power-plan allow-list) → per-operation risk floor (clients may declare higher risk only) → SafetyEngine re-evaluation → serialized execution gate. Accept loop now awaits each handler (no fire-and-forget dispose race) with a 15 s per-connection timeout. `UninstallApplication` no longer runs `cmd.exe /c` — uninstall strings are parsed explicitly (quoted exe / MsiExec pattern / rooted .exe only) and launched directly, with post-uninstall entry verification. Broker entry point enables `--elevate` relaunch, console logging and an elevation check (was a 3-line stub). New `BrokerClient : IPrivilegeBroker` (validate/execute, auto-launch with UAC, honest transport failures). CLI: `broker-exec` / `broker-validate` (reserved `risk=`/`reversibility=` declarations, exit code 3 on refusal).

**Operation honesty.** SetPowerPlan rejects unknown plan names (no silent Balanced fallback) and read-backs the active scheme via `powercfg /getactivescheme`; DisableScheduledTask keeps the `\Microsoft\` guard at privilege level and read-backs `Task.Enabled`; ThrottleProcess read-backs the applied priority; DisableStartupItem verifies every named value is gone before reporting success.

**Crash consistency & restart recovery.** `TransactionState.Interrupted` appended (enum tail only; State default 0 unchanged — no DB migration). Journal: torn/corrupt lines are skipped on load (a torn tail no longer bricks the journal; a corrupt middle line surfaces as a chain break on `recovery-verify`), and rotation-crash between move and append continues sequence numbering from `.prev`. `IRecoveryEngine.RecoverInterruptedAsync` reconciles records left in Registered/Applied/UndoRequested: never-applied → Interrupted (no change made); applied-but-unverified → resumed verification; interrupted undo → inverse re-run and read-back verified; external change → Conflict (never overwritten); no verified inverse → skipped, never claimed recovered; verify failure → auto-rollback with honest Failed detail. Idempotent; journals `Recovered`; runs at startup in the WPF Loaded handler, in the WinUI Recovery Center load, and via CLI `recovery-recover`. Engine mutation gate now also serializes register/execute/undo/recover.

**Concurrency.** RecoveryEngine mutations serialize behind one SemaphoreSlim; broker execution serializes behind its own; journal appends were already gated — a new test drives 8 concurrent appends (200 events, unique sequences, chain verifies after reload).

**Tests (all pending CI):** Core — journal crash-consistency facts (torn tail, corrupt middle, rotation-crash continuation, concurrent appends) and interrupted-transaction facts (10: never-applied, partial-apply rollback, resume verification ×2, interrupted undo ×2, external-change conflict, idempotence, no-false-success without inverse, verify-failure rollback); RecoveryJourney adds capture-fail refusal, undo-capture-fail honesty, and concurrent serialization. Windows — `BrokerSecurityTests` (16 facts): tamper, flipped validate-only, wrong key, expired timestamp, replay, allow-list, reversibility honesty, risk floor, parameter bounds, control chars, malformed nonce, three identity rejections (root/session/self), pipe E2E positive (validate-only does not execute; execute removes an own HKCU test value; oversized frame refused) and pipe E2E identity rejection.

**Documented residual risk** (docs/THREAT_MODEL.md): same-user malware that can write into the installation directory can impersonate the product binary; it remains bounded by signature, allow-list, parameter bounds, risk floor, safety re-evaluation and the hard deny-list — never arbitrary command execution.

CI evidence for Phase 2 (PR #28 head 8d0893a): Windows build + Pester run 46517853257 job 142198225833 passed in 3m34s (all projects with TreatWarningsAsErrors, Windows tests including all 16 BrokerSecurityTests pipe/identity facts and 7 recovery executor facts, Pester, Setup.exe, install/audit smoke), Core unit tests job 142198226426 passed (journal crash-consistency + interrupted-transaction + journey facts), Static analysis job 142198226275 passed, CodeQL run 46517853255 job 142198224946 passed in 4m5s, upgrade test job 142200513336 passed in 3m26s. Compile/CI fixes required along the way: missing Safety using; inbox NamedPipeServerStreamAcl.Create buffer-size parameters; QueryFullProcessImageName instead of the nonexistent Process.Path; GetNamedPipeClientProcessId P/Invoke; record snapshot before mutation in RecoverInterruptedAsync; RequestEnvelope ValidateOnly named-arg casing; Logging.Console/STJ aligned to the .NET 8 line (testhost MissingMethodException); ephemeral RequestSigner for the wrong-key test; probe child process for identity path/session tests; CreateSubKey for the HKCU test value; CS1674 in CLI broker-exec.

## Phase 3 + final simplification (PR #29, pending CI)

Intelligent System Guardian Finalization: the intelligence engine restored and
the product simplified to one shipped UI. Verification is Windows CI only.

### Diagnosis model (restored after branch loss — commit f3a32f8)
- [x] `Recommendation` carries **ActualImpact** (root cause with live evidence) and
      **MeasurableOutcome** (how improvement is verified).
- [x] **10 seed rules**; `Phase3IntelligenceTests` enforces all seven required
      diagnosis fields on a fixture exercising the whole rule set.
- [x] New rules: `gpu-pressure` (VRAM ≥85% / GPU core ≥95%, validated readings only),
      `thermal-pressure` (CPU ≥90°C / GPU ≥88°C, ACPI Estimated), `project-activity`
      (disk pressure ∧ recent project activity; never proposes deleting project data).
- [x] `ProjectScanner`: bounded read-only scan feeding `SystemSnapshot.Projects`
      through the MonitoringHub; per-project failures isolated.
- [x] `SensorMetrics`: PDH GPU counters + registry VRAM + CIM ACPI thermal with
      status/range validation; honest Unavailable gaps; GPU temp stays Unsupported.
      Adapter merges sensor samples; NativeMetrics no longer hard-codes gaps.
- [x] CLI `recommend` prints Impact/Verify; Desktop renders the new fields.

### Simplification (commit 0b3f2e2)
- [x] Capability-parity audit: installer ships WPF `SystemGuardian.Desktop`;
      WinUI `SystemGuardian.App` was never packaged → ported its unique settings
      (profile, protected apps, temp retention, telemetry) + Auto Guardian
      enable/stop into Desktop and removed the WinUI project, WindowsAppSDK and
      CommunityToolkit dependencies, CI step and solution entries.
- [x] Single five-section UI: Dashboard · Performance · Storage & Apps ·
      Auto Guardian · Settings & Recovery — all handlers/x:Names/automation ids
      preserved.
- [x] Removed never-built WiX `Product.wxs`, MSIX `Package.appxmanifest`,
      stale `docs/ROADMAP.md`, unused packages (Options,
      Configuration.Abstractions, PerformanceCounter); docs refreshed;
      version set to 0.7.0.

### One-click self-test (spec §11)
- [x] `guardian selftest` and Desktop "Run system self-test": snapshot collection,
      diagnosis engine, sensor honesty invariant, settings persistence, recovery
      journal, safety policy, GPU/thermal surface, own CPU/RAM — each line
      measured or explicitly skipped; JSON report written to
      `%LOCALAPPDATA%\SystemGuardian\selftest-report.json`. Non-zero exit on
      failure. Real-hardware results are NOT claimed until run on the owner's
      laptop.

### Final feature completion before release (spec §4B, §6, §11)
- [x] **Content-verified duplicates** (`DuplicateFinder`): size → partial SHA-256 →
      full SHA-256 confirmation; read-only; bounded file/byte budgets with an
      honest `Truncated` flag; Storage & Apps → Duplicates tab + CLI
      `guardian duplicates <path>`; Windows tests cover same-partial/different-middle
      mutation so only true content matches are reported.
- [x] **Uninstall-leftover hints** (`UninstallLeftoverScan`): Program Files folders
      claimed by no installed application, well-known shared components skipped,
      labelled review-only; Applications tab button + test.
- [x] **Light/Dark mode**: shared palette keys in `Themes/Light.xaml` /
      `Themes/Dark.xaml`, runtime swap via DynamicResource, persisted in
      `GuardianSettings.Theme`, toggle in the header; light theme keeps the
      classic look (dark control styles load only with the dark dictionary).
