# Implementation Status — System Guardian

> Persistent status for autonomous continuation. Update after every logical increment.
> Environment: Linux sandbox (no local .NET/PowerShell). Windows CI on `windows-latest`
> is the remote compiler/test runner.

## Branch / PR
- Branch: `arena/9d7a6b6d-windows-optimizer`
- PR: https://github.com/Frotan2/Windows-Optimizer/pull/1

## Completed (from prior session)
- Platform-independent core: SafetyEngine + deny-list, hash-chained AuditLogger,
  RecoveryEngine, DecisionEngine + seed rules, ProfileManager (11 profiles),
  SqliteStore, MonitoringHub, CoreModule DI.
- Windows platform adapter (CIM/WMI, PerfCounters, Task Scheduler, Restore points).
- Privilege broker scaffolding (signed requests, allow-list, OperationCatalog).
- WinUI 3 app scaffold (5 pages), background agent, CLI, PowerShell module + Pester.
- Installer (Inno/WiX/MSIX), CI workflows, docs/ADRs.

## Current defects under repair (Phase 1)
- [x] CS0246 GuardianSettings not resolved in IPersistenceStore.cs → added `using SystemGuardian.Core.Configuration;`
- [x] CS0246 RiskLevel not resolved in RiskClassifier.cs → added `using SystemGuardian.Core.Models;`
- [x] NU1102 Microsoft.Win32.TaskScheduler 4.0.0 invalid → pinned 2.11.0 (and added explicit ref to broker).
- [ ] Verify CS0535/CS0738 on SqliteStore were cascade from the above (re-run CI).
- [ ] Re-run CI; inspect Windows-platform/broker/service/cli/app compile errors.

## Verified evidence
- (pending CI re-run) Core + Windows builds green.
- (pending) Core xUnit tests green.
- (pending) Pester green.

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
  will retry or use job annotations).
- GPU/thermal/SMART require vendor SDKs → labeled Unsupported, never fabricated.
- Code signing requires owner certificate (not in repo).
