# System Guardian — Acceptance Criteria

Status: **[x]** verified by CI evidence or unit/integration tests ·
**[ ]** requires real-hardware confirmation (not yet claimed).

## Functional
- [x] Every recommendation exposes reason, evidence, expected benefit, actual
      impact, measurable outcome, risk, dependencies, confidence, and
      reversibility — enforced by `Phase3IntelligenceTests`
      (`Every_diagnosis_states_all_seven_required_fields`, all 10 rules).
- [x] No recommendation is auto-applied; mutating actions require explicit
      approval (RecoveryEngine gates; journey + broker tests).
- [x] Audit log is append-only and tamper-evident (hash-chain verified on read;
      HashChainAndAuditTests).
- [x] Rollback exists for every destructive operation, or the risk is
      explicitly stated and requires elevated, documented approval
      (journaled recovery with verified inverses; declared-reversibility
      honesty tests).
- [x] Emergency Stop halts all maintenance within one sampling interval —
      one-step stop switches off the background agent (settings read every
      ≤30 s tick), removes the scheduled audit task, cancels pending cleanups
      and revokes the temp policy (EmergencyStop in Auto Guardian; task
      lifecycle covered by Pester).
- [x] Metrics are tagged `Measured`/`Estimated`/`Unavailable`/`Unsupported`;
      the UI renders them distinctly; the decision engine discounts weak
      evidence (SensorHonestyTests enforce value↔confidence agreement).

## Safety
- [x] Hard deny-list verified by unit tests: Defender, Firewall, Windows
      Update, UAC, BitLocker, Secure Boot, recovery services, essential
      services (SafetyEngine tests).
- [x] Cleanup never deletes personal files, browser profiles, project files,
      or paths outside an explicit allow-list; reparse/symlink protection
      verified (cleanup preview + guards; duplicate/leftover scans are
      read-only).
- [x] Privilege broker rejects any operation not in its fixed allow-list
      (BrokerSecurityTests, 16 facts).

## Performance budgets (agent must not violate)
| Metric | Target |
|---|---|
| Idle CPU (agent) | < 0.5% average over 5 min |
| Idle memory (agent) | < 80 MB working set |
| UI cold start | < 2.5 s on SSD |
| Full scan duration | < 60 s on typical consumer PC |
| Background disk writes | < 1 MB/min when idle |
| Battery impact (passive) | < 1% per hour on a 50 Wh battery |

- [ ] **Not yet measured on the target hardware.** These remain engineering
      targets. Capture real numbers with `guardian selftest` (or the in-app
      system self-test) on the HP Envy / RTX 4060; the report includes
      measured own-process CPU/RAM. No budget above is claimed as met.

## Reliability
- [x] Agent survives transient CIM/WMI/perf-counter failures without crashing
      (per-stream fail-closed fallbacks in MonitoringHub + sensors).
- [x] Failed maintenance rolls back or records a safe-failure state
      (journey tests: verify-failure rollback, conflict, idempotence).
- [x] Scheduled tasks recover after reboot and after the agent is updated
      (task lifecycle Pester + upgrade job 0.6.1 → current).

## Compatibility
- [x] Builds and passes CI on `windows-latest` for the supported TFMs.
- [ ] Runs on Windows 10 21H2+ and Windows 11 without admin on launch —
      installer is `PrivilegesRequired=lowest` and CI launch tests pass, but
      the exact OS matrix on physical machines is owner-confirmed only.

## Distribution
- [x] Installer produces a clean install and uninstall (Pester + smoke +
      upgrade jobs).
- [x] Portable build runs from a folder without install (smoke test executes
      the published binaries directly).
- [x] Release artifacts include checksum manifest (`SHA256SUMS.txt`, verified
      on the release runner before upload).
- [x] Unsigned builds are clearly labeled (release notes, README, VERSION
      report).

## Testing gates
- [x] Unit tests (core) green on every push.
- [x] Integration tests (Windows) green in CI.
- [x] Static analysis (analyzers + `dotnet format`) green in CI.
- [x] Dependency and security scanning / CodeQL clean.
- [x] Broken builds are never merged (all PRs green before merge).
