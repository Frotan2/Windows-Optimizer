# System Guardian — Acceptance Criteria

## Functional
- [ ] Every recommendation exposes reason, evidence, expected benefit, risk,
      dependencies, confidence, and reversibility.
- [ ] No recommendation is auto-applied; mutating actions require explicit approval.
- [ ] Audit log is append-only and tamper-evident (hash chain verified on read).
- [ ] Rollback exists for every destructive operation, or the risk is explicitly
      stated and requires elevated, documented approval.
- [ ] Emergency Stop halts all maintenance within one sampling interval.
- [ ] Metrics are tagged `Measured`/`Estimated`/`Unavailable`/`Unsupported`; the UI
      renders them distinctly; the decision engine discounts weak evidence.

## Safety
- [ ] Hard deny-list verified by unit tests: Defender, Firewall, Windows Update,
      UAC, BitLocker, Secure Boot, recovery services, essential services.
- [ ] Cleanup never deletes personal files, browser profiles, project files, or
      paths outside an explicit allow-list; reparse/symlink protection verified.
- [ ] Privilege broker rejects any operation not in its fixed allow-list.

## Performance budgets (agent must not violate)
| Metric | Target |
|---|---|
| Idle CPU (agent) | < 0.5% average over 5 min |
| Idle memory (agent) | < 80 MB working set |
| UI cold start | < 2.5 s on SSD |
| Full scan duration | < 60 s on typical consumer PC |
| Background disk writes | < 1 MB/min when idle |
| Battery impact (passive) | < 1% per hour on a 50 Wh battery |

Benchmarks are captured before and after every major optimization and stored in
the audit log. Claims of improvement require a reproducible measurement.

## Reliability
- [ ] Agent survives transient CIM/WMI/perf-counter failures without crashing.
- [ ] Failed maintenance rolls back or records a safe-failure state.
- [ ] Scheduled tasks recover after reboot and after the agent is updated.

## Compatibility
- [ ] Builds and passes CI on `windows-latest` for the supported TFMs.
- [ ] Runs on Windows 10 21H2+ and Windows 11 without admin on launch.

## Distribution
- [ ] Installer produces a clean install and uninstall.
- [ ] Portable build runs from a folder without install.
- [ ] Release artifacts include checksum/signature manifest.
- [ ] Unsigned builds are clearly labeled.

## Testing gates
- Unit tests (core) green on every push.
- Integration tests (Windows) green in CI.
- Static analysis (analyzers + `dotnet format`) clean.
- Dependency and security scanning clean (or triaged).
- CodeQL clean (or triaged).
- Broken builds are never merged.
