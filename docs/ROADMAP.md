# System Guardian — Roadmap & Progress

Status legend: ✅ done · 🟡 partial · ⬜ not started.

## Phase 0 — Audit & baseline (✅)
- [x] Inspect repository and existing PowerShell prototype.
- [x] Identify defects and architectural debt (see `docs/THREAT_MODEL.md`).
- [x] Define architecture, threat model, compatibility matrix, acceptance criteria.

## Phase 1 — Core engine (✅ foundation, 🟡 expanding)
- [x] Platform-independent `SystemGuardian.Core` scaffold.
- [x] Metric confidence taxonomy and domain models.
- [x] `SafetyEngine` with risk classification, deny-lists, dry-run, approval gating.
- [x] `AuditLogger` with hash-chained, tamper-evident records.
- [x] `RecoveryEngine` rollback records + restore-point integration contract.
- [x] `DecisionEngine` rule framework and seed rules.
- [x] `ProfileManager` with 11 performance profiles and workload detection.
- [x] Persistence contracts (SQLite) and repositories.
- [x] Unit tests for the core (runs cross-platform).

## Phase 2 — Windows platform layer (🟡)
- [x] `IPlatformAdapter` and `SystemGuardian.Platform.Windows` scaffold.
- [x] CIM/WMI collectors: CPU, RAM, disk, battery, OS, apps, services, tasks.
- [x] Performance Counter + ETW hooks (structure; ETW decoding stubbed for safety).
- [x] Task Scheduler management (weekly audit, smart maintenance).
- [x] System Restore point creation contract.
- [x] Storage Sense integration + safe temp cleanup (reparse-point protected).
- [ ] Real-time GPU/thermal readings (vendor APIs isolated behind adapters).

## Phase 3 — Privilege broker (🟡)
- [x] Broker service scaffold with signed, allow-listed request validation.
- [x] Operation catalog (narrowly scoped, parameterized).
- [ ] Code signing pipeline wiring (owner-provided certificate).

## Phase 4 — Background agent (🟡)
- [x] `SystemGuardian.Service` scaffold with idle detection and workload pause.
- [ ] Full maintenance orchestration + conflict prevention.

## Phase 5 — UI (🟡)
- [x] WinUI 3 app scaffold, theming (light/dark), navigation shell.
- [x] Overview Dashboard, Live Monitor, Smart Recommendations, Recovery Center, Settings viewmodels.
- [ ] Remaining manager pages wired to live data.

## Phase 6 — PowerShell modernization (✅)
- [x] `SystemGuardian` module: audit, safe temp cleanup, scheduled task mgmt.
- [x] Safety policy (never disable Defender/Firewall/UAC/etc.), dry-run, audit log.
- [x] Pester tests referenced by CI.

## Phase 7 — Packaging & distribution (🟡)
- [x] WiX installer project + Inno Setup script + MSIX manifest.
- [x] Installer build script with integrity verification steps.
- [ ] Signed release pipeline (owner certificate).

## Phase 8 — CI/CD & quality (✅ foundation)
- [x] GitHub Actions: Windows build, test, analyzers, dependency + security scanning, release artifacts.
- [x] CodeQL security analysis workflow.
- [ ] Coverage gating thresholds tuned after baselining.

## Risks / escalations
- **Code signing**: requires an EV/Authenticode certificate owned by the project
  owner. Unsigned builds will be clearly labeled "unsigned / not verified".
- **GPU/thermal vendor APIs**: NVIDIA/AMD/Intel SDKs have license and
  redistribution constraints; readings are surfaced only when a safe,
  license-compliant adapter is available.
- **Real-machine destructive testing**: only after owner approval in an isolated
  environment.
