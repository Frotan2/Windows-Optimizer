# Implementation Status — System Guardian

> Persistent status for autonomous continuation. Update after every logical increment.
> Environment: Linux sandbox (no local .NET/PowerShell). Windows CI on `windows-latest`
> is the remote compiler/test runner.

## Branch / PR
- Branch: `arena/e938817d-windows-optimizer`
- PR: https://github.com/Frotan2/Windows-Optimizer/pull/1

## Completed (from prior sessions)
- Platform-independent core: SafetyEngine + deny-list, hash-chained AuditLogger,
  RecoveryEngine, DecisionEngine + seed rules, ProfileManager (11 profiles),
  SqliteStore, MonitoringHub, CoreModule DI.
- Windows platform adapter (CIM/WMI, PerfCounters, Task Scheduler, Restore points).
- Privilege broker scaffolding (signed requests, allow-list, OperationCatalog).
- WinUI 3 app scaffold (5 pages), background agent, CLI, PowerShell module + Pester.
- Installer (Inno/WiX/MSIX), CI workflows, docs/ADRs.

## Current defects under repair (Phase 1) — RESOLVED
- [x] CS0246 GuardianSettings not resolved in IPersistenceStore.cs → added `using SystemGuardian.Core.Configuration;`
- [x] CS0246 RiskLevel not resolved in RiskClassifier.cs → added `using SystemGuardian.Core.Models;`
- [x] NU1102 Microsoft.Win32.TaskScheduler 2.11.0 invalid → the package ID is
      `TaskScheduler` (namespace stays `Microsoft.Win32.TaskScheduler`); 2.11.0
      confirmed on nuget.org. Fixed in Platform.Windows + PrivilegeBroker.
- [x] CS0246/CS1591 on SqliteStore were cascade from the above.
- [x] PrivilegeBroker CS0246 ProtectedData → added
      `System.Security.Cryptography.ProtectedData` 8.0.0 (DPAPI is not in the
      net8.0 base class library).
- [x] CS0122 RestorePointHelper inaccessible across assemblies → made `public`.
- [x] CLI CS0136 `var args = args.ToList()` shadowing → renamed local to `argv`.
- [x] App CS0246 MonitoringHub unresolved in Agent/Cli/3 ViewModels → added
      `using SystemGuardian.Core.Monitoring;`.
- [x] App missing `Assets\app.ico` (ApplicationIcon) → removed the reference.
- [x] Core unit test `Protected_user_directory_is_denied` failing → SafetyEngine
      now scans every path segment via `IsProtectedDirectory`, so
      `C:\Users\me\Documents\old` is denied.
- [ ] Re-run CI; confirm Windows build, broker, service, CLI, App all compile.
- [ ] Confirm Core xUnit tests green; Pester green.
- [ ] Confirm CodeQL green (it builds Core/Platform/Broker/Service/Cli).

## Verified evidence
- Core compilation + static analysis: PASS (prior session).
- Core xUnit tests: fix applied for the protected-path assertion; pending CI re-run.
- Windows build + Pester: package/compile fixes applied; pending CI re-run.
- CodeQL: should clear once the Windows-side builds compile; pending CI re-run.

## Next steps after build is green
- Phase 2: Harden broker (bounded message size, safe pipe disposal, nonce eviction
  without clearing, caller auth/ACL, fail-closed), remove shell-based uninstall →
  MSI-only uninstall; real Emergency Stop persisted + enforced.
- Phase 3: Replace placeholders (approval executes via broker; agent performs verified
  maintenance; installer produces self-contained Setup.exe).
- Phase 4–6: Expand optimization engine + adaptive agent + HP ENVY/RTX 4060 specifics
  (protect NVIDIA/CUDA/FFmpeg/Python/Git/HP/Adobe/trading).
- Phase 7–9: Complete UI pages, single canonical Inno installer built in CI
  (choco install innosetup), produce Setup.exe + SHA256SUMS + SBOM + TEST-REPORT.md.
- Phase 10–11: QA, release gate, labeled experimental pre-release.

## Known risks / blockers
- Cannot compile/test locally; relies on CI logs (log download was transiently EOF —
  retry or use job annotations).
- GPU/thermal/SMART require vendor SDKs → labeled Unsupported, never fabricated.
- Code signing requires owner certificate (not in repo).
