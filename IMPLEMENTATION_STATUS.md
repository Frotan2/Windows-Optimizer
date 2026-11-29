# Implementation Status — System Guardian

> Persistent status for autonomous continuation. Update after every logical increment.
> Environment: Linux sandbox (no local .NET/PowerShell). Windows CI on `windows-latest`
> is the remote compiler/test runner.

## Branch / PR
- Branch: `arena/e938817d-windows-optimizer` (head `22d2314`)
- PR: https://github.com/Frotan2/Windows-Optimizer/pull/2  (PR #1 superseded — its head
  could not be re-pointed; PR #2 carries all previous work)

## Completed (from prior sessions)
- Platform-independent core: SafetyEngine + deny-list, hash-chained AuditLogger,
  RecoveryEngine, DecisionEngine + seed rules, ProfileManager (11 profiles),
  SqliteStore, MonitoringHub, CoreModule DI.
- Windows platform adapter (CIM/WMI, PerfCounters, Task Scheduler, Restore points).
- Privilege broker scaffolding (signed requests, allow-list, OperationCatalog).
- WinUI 3 app scaffold (5 pages), background agent, CLI, PowerShell module + Pester.
- Installer (Inno/WiX/MSIX), CI workflows, docs/ADRs.

## CI run #6 (branch head 22d2314) — results
- Static analysis (`analyze`): **PASS** (NU1102/CS0136/CS0246 fixes resolved).
- Core unit tests (`core-tests`): **FAIL** — `Restore & test core` exit 1
  (job 141252580888). Root cause not visible in logs (log hosts egress-blocked from
  sandbox); CI now streams full `dotnet test` output + TRX to expose it.
- Windows build + Pester (`windows-build`): **FAIL** — job 14125258090.
- CodeQL: **FAIL** (builds Core/Platform/Broker/Service/Cli only).

## Current defects under repair (Phase 1) — IN PROGRESS
- [x] NU1102 `Microsoft.Win32.TaskScheduler` 2.11.0 invalid → package ID is
      `TaskScheduler` (namespace stays `Microsoft.Win32.TaskScheduler`); 2.11.0
      confirmed on nuget.org. Fixed in Platform.Windows + PrivilegeBroker.
- [x] PrivilegeBroker CS0246 ProtectedData → added
      `System.Security.Cryptography.ProtectedData` 8.0.0 (DPAPI not in the
      net8.0 base class library).
- [x] CS0122 RestorePointHelper inaccessible across assemblies → made `public`.
- [x] CLI CS0136 `var args = args.ToList()` shadowing → renamed local to `argv`.
- [x] App CS0246 MonitoringHub unresolved in Agent/Cli/3 ViewModels → added
      `using SystemGuardian.Core.Monitoring;`.
- [x] App missing `Assets\app.ico` (ApplicationIcon) → removed the reference.
- [x] Core unit test `Protected_user_directory_is_denied` → SafetyEngine scans
      every path segment via `IsProtectedDirectory`.
- [x] **WindowsPlatformAdapter CS1061** — `ExecAction.Command` does not exist;
      package API verified (ExecAction exposes `Path`, `Arguments`,
      `WorkingDirectory`). Fixed: `act?.Path`.
- [x] **WindowsPlatformAdapter CS1503** — `WorkingSetMB` needs `long`, was fed a
      `double`. Fixed with an explicit, overflow-safe `ToWorkingSetMb(ulong)`
      helper (bytes → whole MB, clamped to `long.MaxValue`); units preserved.
- [x] **PowerShell module missing** — Pester imports
      `modules/SystemGuardian/SystemGuardian.psd1`, which did not exist (windows
      job Pester failure). Created `SystemGuardian.psm1` (safety policy mirror,
      `Test-GuardianOperation`, `Get/Remove-GuardianTempFiles`, `Get-GuardianAudit`)
      + `SystemGuardian.psd1` manifest.
- [x] `SeedRules.ResourceHogRule` displayed a doubled `%%` in the description →
      fixed to a single `%`.
- [x] **Core test `Chain_verifies_when_untampered` / `Tampered_record_is_detected`**
      — `AuditRecord.Create` did not set the `Timestamp` used for the hash
      (hash input was a different `UtcNow` than the record's), so verification
      always failed after a JSON round-trip. Fixed: `Create` now takes the exact
      timestamp; `AuditLogger.RecordAsync` passes one `now` to both.
- [x] **Core test `Settings_round_trip_preserves_protection_list`** — System.Text.Json
      on .NET 8 cannot deserialize `IReadOnlySet<string>` (`$.Protection.AppNames`).
      Fixed: `ProtectionList` properties are now `HashSet<string>` (STJ-friendly;
      `IsProtected` still compares case-insensitively).
- [x] **CI observability** — build steps emit compiler errors as `::error::`
      annotations on failure; failed test names + assertion messages are emitted
      as annotations and posted to the PR as a comment digest. (Root cause of the
      core-test failures was invisible until this landed.)
- [x] **PrivilegeBroker CS0104** — `Task` ambiguous between
      `Microsoft.Win32.TaskScheduler.Task` and `System.Threading.Tasks.Task`.
      Fixed: `using Task = System.Threading.Tasks.Task;` alias + the four
      await-less async methods converted to sync `Task.FromResult` (CS1998 gone).
- [x] **Service CS0117/CS0246** — `Agent.cs` missing
      `using Microsoft.Extensions.DependencyInjection;` and
      `using SystemGuardian.Core.Auditing;`; `Program.cs` (top-level statements,
      global namespace) missing `using SystemGuardian.Service;` for `Agent`.
      Fixed.
- [x] **WinUI App XamlCompiler failure (MSB3073)** — x:Bind type mismatches:
      `TextBlock.Text` (string) bound to enums/bool
      (`Category`, `Risk`, `SystemRestorePointCreated`) and `NumberBox.Value`
      (double) bound to `int` TempRetentionDays. Fixed: `ToString()` in the
      x:Bind paths; VM `TempRetentionDays` is now `double` (cast to int on save).
- [ ] Re-run CI; confirm Windows build, broker, service, CLI, App compile;
      Pester green; CodeQL green; Setup.exe builds.
- [ ] `release.yml` references `installer/SystemGuardian.iss` — now created;
      Setup.exe build added to the windows-build job (choco innosetup).

## Phase 1 gates — current status (run at f2678a4)
- Static analysis: PASS
- Core unit tests: PASS
- CodeQL (C#): PASS
- Windows build + Pester: IN PROGRESS (App XAML fixed; awaiting confirmation)
- Setup.exe (Inno Setup) build: part of the windows-build job

## Verified evidence
- Core compilation + static analysis: PASS (CI `analyze` job, run #6).
- Core xUnit tests: fix applied for protected-path assertion; runtime failure
  cause not yet reproduced — awaiting observable CI output.
- Windows build + Pester: package/compile fixes + PowerShell module applied;
  pending CI re-run.
- CodeQL: builds non-UI projects only; pending CI re-run.

## Next steps after build is green
- Phase 2: Harden broker (bounded message size, safe pipe disposal, nonce eviction
  without clearing, caller auth/ACL, fail-closed), MSI-only uninstall; real
  Emergency Stop persisted + enforced.
- Phase 3: Replace placeholders (approval executes via broker; agent performs
  verified maintenance; installer produces self-contained Setup.exe).
- Phase 4–6: Expand optimization engine + adaptive agent + HP ENVY/RTX 4060
  specifics (protect NVIDIA/CUDA/FFmpeg/Python/Git/HP/Adobe/trading).
- Phase 7–9: Complete UI pages, single canonical Inno installer built in CI
  (choco install innosetup), produce Setup.exe + SHA256SUMS + SBOM + TEST-REPORT.md.
- Phase 10–11: QA, release gate, labeled experimental pre-release.

## Known risks / blockers
- Cannot compile/test locally; relies on CI logs. Sandbox egress blocks the GitHub
  log-download hosts (results-receiver / Azure blob); `fetch_page` of the job HTML
  page is the working channel to read CI output.
- GPU/thermal/SMART require vendor SDKs → labeled Unsupported, never fabricated.
- Code signing requires owner certificate (not in repo).
