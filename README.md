# System Guardian — Windows audit preview

**Not a stable release.** The current preview is read-only: monitoring and recommendations, no automatic optimization, privileged changes, application removal or rollback execution. The elevated background service and broker are not distributed. Optional, user-approved scheduled CPU/RAM auditing runs as the signed-in user only when idle and on AC power. Use supported Windows Settings to make changes yourself. No signing certificate is configured.

Install only after the exact commit passes Windows CI and the installer smoke test. For initial validation use a disposable Windows environment. The canonical build is `installer/build.ps1`; its outputs are a per-user x64 installer and SHA-256 manifest. The installer packages self-contained app and CLI, does not require elevation, removes its own scheduled audit during uninstall, and preserves local user data.

See [implementation status](IMPLEMENTATION_STATUS.md) for verified evidence and blockers. Architecture documents describe intended design, not verified capabilities.

## Prior project documentation (design intent)

# System Guardian

**An intelligent, safe, measurable Windows optimization & maintenance platform.**

System Guardian is a local-first Windows agent that keeps a PC fast, stable,
secure, and efficient — without fabricated metrics, irresponsible “health scores,”
or destructive behavior. It runs on Windows 10 21H2+ and Windows 11, including
when you are offline and when ChatGPT (or any AI) is closed.

> **Build status:** CI builds the platform-independent core and all Windows
> components on `windows-latest`, runs the core unit tests cross-platform, and
> executes the PowerShell Pester suite. See `.github/workflows`.

> **Signing:** Released binaries are **not** Authenticode-signed in this repo.
> Unsigned builds are always labeled `UNSIGNED / NOT VERIFIED`. Code signing
> requires an owner-provided certificate (see `installer/sign.ps1`).

---

## What it does

| Area | Capability |
|---|---|
| **Monitoring** | CPU, RAM, disk, processes, startup, services, scheduled tasks, installed apps, battery, security, updates, reliability, drivers. Every value is tagged `Measured` / `Estimated` / `Unavailable` / `Unsupported` — GPU & thermal sensors are shown only when a license-compliant source exists; never faked. |
| **Smart recommendations** | Context-aware, fully explained: reason, evidence, expected benefit, risk, dependencies, confidence, reversibility, and a safe alternative. Nothing is applied automatically. |
| **Safety engine** | Central gatekeeper. Hard deny-list: Defender, Firewall, Windows Update, UAC, BitLocker, Secure Boot, recovery services, essential services. Dry-run, approval gating, risk classification, rollback. |
| **Privilege broker** | A separately-installed, elevated, code-signed process that performs *only* allow-listed, parameterized operations after verifying a signed, non-replayable request. |
| **Background agent** | Event-driven, adaptive sampling, idle detection, and workload-aware pausing (gaming, trading, rendering, meetings, low battery, thermal throttling). |
| **Profiles** | 11 performance profiles (Smart Adaptive, Max Performance, Balanced, Dev, Trading, Gaming, Battery Saver, Silent/Thermal, Auto Maintenance, Custom…) with protected-app lists. |
| **Cleanup** | Safe temp-file analysis with reparse-point / symlink protection, retention policies, quarantine option, and preview-only by default. |
| **Recovery** | Hash-chained, tamper-evident audit log; per-change rollback records; optional System Restore points; Emergency Stop. |
| **UI** | WinUI 3 (Fluent) with Overview, Live Monitor, Recommendations, Recovery Center, Settings; light/dark themes; system tray. |

## Architecture

```
UI (WinUI 3)  ──►  Core (platform-independent)  ──►  Platform.Windows (CIM/WMI, PerfCounters, ETW, Task Scheduler, Restore)
                        │  Safety · Decisions · Audit · Recovery · Persistence · Profiles
                        └─►  Privilege Broker (elevated, allow-listed, signed requests)
```

The **core** (`src/SystemGuardian.Core`) contains **no Windows-specific APIs** and is
unit-tested on any OS. Windows-only code lives in `net8.0-windows` projects. See
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md), [`docs/THREAT_MODEL.md`](docs/THREAT_MODEL.md),
[`docs/COMPATIBILITY_MATRIX.md`](docs/COMPATIBILITY_MATRIX.md), and
[`docs/ACCEPTANCE_CRITERIA.md`](docs/ACCEPTANCE_CRITERIA.md).

## Repository layout

```
src/SystemGuardian.Core/            Platform-independent engine (safety, decisions, audit, recovery, persistence, profiles)
src/SystemGuardian.Platform.Windows/ Windows CIM/WMI, Performance Counters, Task Scheduler, System Restore
src/SystemGuardian.PrivilegeBroker/  Elevated, allow-listed, signed-request executor
src/SystemGuardian.Service/          Background maintenance agent (Windows Service)
src/SystemGuardian.Cli/              Headless CLI (audit / recommend / cleanup-preview / safety-policy)
src/SystemGuardian.App/             WinUI 3 desktop application
tests/SystemGuardian.Core.Tests/    xUnit tests (cross-platform)
tests/SystemGuardian.Tests/         Pester tests for the PowerShell module
modules/SystemGuardian/             Modernized PowerShell module (audit, safe cleanup, scheduled audit)
installer/                          Inno Setup, WiX, MSIX, signing & integrity scripts
docs/                               Architecture, ADRs, threat model, compatibility, acceptance, roadmap
.github/workflows/                  CI, CodeQL, release
```

## Quick start (development, on Windows)

```powershell
# Build everything
dotnet build SystemGuardian.sln -c Release

# Run the desktop app
dotnet run --project src/SystemGuardian.App

# Headless CLI
dotnet run --project src/SystemGuardian.Cli -- audit
dotnet run --project src/SystemGuardian.Cli -- recommend
dotnet run --project src/SystemGuardian.Cli -- safety-policy

# PowerShell module
Import-Module ./modules/SystemGuardian/SystemGuardian.psd1
Get-GuardianAudit
Get-GuardianTempFiles -OlderThanDays 14
Test-GuardianOperation -OperationKey DisableStartupItem -Risk Low -Parameters @{ names = 'Spotify' }
```

## Testing

```powershell
# Core (cross-platform)
dotnet test tests/SystemGuardian.Core.Tests -c Release

# PowerShell module (Windows, Pester 5)
Invoke-Pester tests/SystemGuardian.Tests
```

## Safety invariants (non-negotiable)

- Never disables Windows Defender, Firewall, Windows Update, UAC, BitLocker,
  Secure Boot, or recovery services.
- Never uses indiscriminate registry cleaners, RAM flushing, mass service
  disabling, or unsupported kernel modifications.
- Never deletes personal files, browser profiles, project files, or `.git`.
- Every destructive action requires explicit approval and a rollback plan; the
  audit log is hash-chained and tamper-evident.

## License

MIT — see [LICENSE](LICENSE).
