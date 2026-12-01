# System Guardian — Architecture

System Guardian is an adaptive, autonomous Windows maintenance agent. It is
designed to be **safe first, measurable second, and intrusive never**. This
document describes the target architecture, the current implementation status,
and the boundaries between subsystems.

> Build-environment note: the reference build/test environment for this
> repository is Windows (GitHub Actions `windows-latest`). The platform-independent
> core (`SystemGuardian.Core`) intentionally contains **no Windows-specific APIs**
> so it can be unit-tested on any OS. Windows-only projects target
> `net8.0-windows` and are exercised by the Windows CI pipeline.

## Design principles

1. **Safety is a non-negotiable architectural property, not a feature toggle.**
   A central `SafetyEngine` gates every mutating operation. No subsystem may
   perform a privileged or destructive change without passing through it.
2. **Never fabricate metrics.** Every value is tagged with a confidence level:
   `Measured`, `Estimated`, `Unavailable`, or `Unsupported`. The UI renders
   them differently and the decision engine discounts `Estimated`/`Unavailable`
   evidence accordingly.
3. **Explainability over magic.** Every recommendation carries its reason,
   evidence, expected benefit, risk, dependencies, confidence, and
   reversibility. No opaque "health score" is presented as fact.
4. **Least privilege.** The desktop app runs as a standard user. A separately
   installed, code-signed **Privilege Broker** performs narrowly scoped
   elevated operations after verifying a signed, allow-listed request.
5. **Local-first.** All intelligence runs offline. Optional AI integrations are
   isolated, privacy-preserving, and can never execute unrestricted system
   commands.
6. **Measurable or silent.** The agent benchmarks before and after changes and
   only reports gains it can reproduce.
7. **Modularity / separation of concerns.** UI, monitoring, decisions, safety,
   persistence, privileged ops, and platform integrations are independent
   assemblies communicating through strongly typed contracts.

## Layered architecture

```
┌──────────────────────────────────────────────────────────────────┐
│  Presentation            WPF (SystemGuardian.Desktop)              │
│  - Dashboard · Performance · Storage & Apps · Auto Guardian ·       │
│    Settings & Recovery                                              │
└───────────────▲───────────────────────────────────┬──────────────┘
                │ direct local service calls         │
┌───────────────┴───────────────────────────────────▼──────────────┐
│  Application / Host     SystemGuardian.Service (background agent)   │
│                         SystemGuardian.Cli (headless/CI)           │
└───────────────▲───────────────────────────────────┬──────────────┘
                │                                    │
┌───────────────┴───────────────────────────────────▼──────────────┐
│  Core (platform-independent, net8.0)                               │
│  - MonitoringHub        (orchestration, adaptive sampling)          │
│  - DecisionEngine       (rules -> Recommendations)                  │
│  - SafetyEngine         (risk classification, gating, dry-run)      │
│  - ProfileManager       (performance profiles + workload detection) │
│  - AuditLogger          (append-only, hash-chained)                 │
│  - Persistence          (SQLite: history, config, rollback)         │
│  - RecoveryEngine       (rollback plans, restore points)            │
│  - Contracts / Models   (metrics, recommendations, operations)      │
└───────────────▲───────────────────────────────────┬──────────────┘
                │ IPlatformAdapter                   │ IPrivilegeBroker
┌───────────────┴───────────────────────────────────▼──────────────┐
│  Platform.Windows (net8.0-windows)                                 │
│  - CIM/WMI, Performance Counters, ETW, Task Scheduler,            │
│    PowerShell bridge, Storage Sense, System Restore                │
└───────────────▲───────────────────────────────────┬──────────────┘
                │ named-pipe, signed requests        │
┌───────────────┴───────────────────────────────────▼──────────────┐
│  PrivilegeBroker (elevated, separately installed, code-signed)     │
│  - Validates allow-listed, signed operation requests               │
│  - Executes only narrowly scoped, parameterized actions            │
└───────────────────────────────────────────────────────────────────┘
```

## Assemblies

| Assembly | TFM | Responsibility |
|---|---|---|
| `SystemGuardian.Core` | `net8.0` | Platform-independent engine, models, safety, decisions, persistence contracts, audit, recovery. |
| `SystemGuardian.Platform.Windows` | `net8.0-windows` | CIM/WMI, Performance Counters, ETW, Task Scheduler, System Restore, Storage Sense, PowerShell bridge. |
| `SystemGuardian.PrivilegeBroker` | `net8.0-windows` | Elevated, allow-listed operation executor. |
| `SystemGuardian.Service` | `net8.0-windows` | Background maintenance agent (packaged background task / service). |
| `SystemGuardian.Desktop` | `net8.0-windows` | Canonical WPF desktop UI (five-section layout). |
| `SystemGuardian.Cli` | `net8.0-windows` | Headless console for CI and power users. |
| `SystemGuardian.Core.Tests` | `net8.0` | Unit + contract tests for the core (runs on any OS). |

## Metric confidence taxonomy

```csharp
enum MetricConfidence { Measured, Estimated, Unavailable, Unsupported }
```

- `Measured` — read directly from a sensor/API (e.g. `Win32_Processor.LoadPercentage` is *not* measured-accurate; see notes).
- `Estimated` — derived or interpolated (e.g. GPU power from a model).
- `Unavailable` — query failed or hardware absent.
- `Unsupported` — the current Windows edition/hardware cannot provide it.

## Safety invariants (enforced by code, not documentation)

- The broker and safety engine contain hard deny-lists: Windows Defender,
  Windows Firewall, Windows Update, UAC, BitLocker, recovery services,
  Secure Boot, and essential Windows services are never disabled, removed, or
  weakened.
- Every destructive operation requires an explicit, per-operation approval and
  produces a `RollbackRecord` before execution (transactional where supported).
- A global **Emergency Stop** flushes all in-flight maintenance and disables
  the agent until re-enabled by the user.
- Audit records are written through a hash chain; tampering is detectable.

## Persistence

SQLite (`Microsoft.Data.Sqlite`, cross-platform) stores:
- Audit log (append-only, hash-chained).
- Metric history (downsampled rollups).
- Recommendations and their lifecycle.
- Configuration and protection lists.
- Rollback plans and recovery state.

## Development constraints honored

- Dependency injection via `Microsoft.Extensions.DependencyInjection`.
- Structured logging via `Microsoft.Extensions.Logging`.
- Strongly typed contracts; no `dynamic` in the core path.
- Bounded concurrency, async I/O, adaptive sampling to stay within
  [performance budgets](ACCEPTANCE_CRITERIA.md#performance-budgets).
