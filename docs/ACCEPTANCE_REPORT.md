# System Guardian 0.7.0 — Verification & Acceptance Report

**Scope:** Phase 3 (unified intelligence engine, restored after branch loss),
final simplification (single shipped UI, five-section layout, dead weight
removed), one-click self-test. Branch `arena/cbaa060d-windows-optimizer`,
PR #29.

## Verification evidence (GitHub Actions — the only build gate; no local SDK)

| Gate | Result | Evidence (run 46572890568, head 95c31c8) |
|---|---|---|
| Windows build + Pester (all projects, warnings-as-errors, installer build, install/audit smoke, UI launch) | ✅ pass | 2m46s |
| Core unit tests (incl. Phase 3 completeness invariant, per-rule fixtures, ProjectScanner temp-dir facts) | ✅ pass | 25s |
| Windows tests (BrokerSecurity 16, recovery executors, **SensorHonesty** value↔confidence invariants) | ✅ pass | included in Windows job |
| Static analysis (format + Core build with warnings-as-errors) | ✅ pass | 37s |
| Upgrade 0.6.1 → current (install → upgrade → uninstall) | ✅ pass | 3m24s |
| CodeQL (C#) | ✅ pass | 4m41s |

An independent earlier run (46571984035, head ec67295) also passed all six
gates. Compile/CI fixes along the way: PDH struct member name, MMI
`QueryInstances` overload, null-suppression under warnings-as-errors.

## Acceptance criteria status

**Verified in CI (this increment):**
- Every recommendation exposes reason, evidence, expected benefit, actual
  impact, measurable outcome, risk, confidence, reversibility — enforced by
  `Every_diagnosis_states_all_seven_required_fields` over all 10 rules.
- No recommendation is auto-applied; mutating actions require explicit
  approval (RecoveryEngine gates; unchanged, regression-tested).
- Metrics tagged Measured/Estimated/Unavailable/Unsupported; sensor honesty
  invariant test fails on any value/confidence disagreement; UI renders the
  fields distinctly.
- Hard deny-list, cleanup allow-list and broker allow-list tests unchanged
  and green (SafetyEngine 17, BrokerSecurity 16).
- Agent survives collector failures (per-stream fail-closed fallbacks,
  including the new project scanner and sensors).
- CI green on windows-latest; broken builds never merged; CodeQL clean.
- Installer produces clean install/upgrade/uninstall (Pester + smoke +
  upgrade jobs); SHA-256 manifest produced; unsigned builds labeled.

**Engineering targets — NOT yet measured (must not be claimed):**
- Idle CPU <1%, background memory <50 MB, application memory <150 MB, UI
  cold start, scan duration. These are targets, not results. Run
  `guardian selftest` (or the Desktop "Run system self-test" button) on the
  HP Envy / RTX 4060 to capture real numbers into
  `%LOCALAPPDATA%\SystemGuardian\selftest-report.json`.

**Pending real-hardware acceptance (owner-run, separately confirmed):**
- GPU/VRAM/thermal readings against the actual NVIDIA + ACPI sensor stack.
- Interactive UI responsiveness, light/dark, High-DPI on the target laptop.
- Physical idle/disk/battery behavior.

## Final increment (PR #31, head 167e55f — all six gates green)

Windows build + Pester 3m05s · Core tests 31s · Static analysis 24s ·
Upgrade 0.6.1→current 2m56s · CodeQL 4m26s (runs 46580390622 / 46580390593).

Closes the remaining product-spec gaps: content-verified duplicate detection
(full SHA-256; test proves same-partial/different-middle files are excluded),
advisory uninstall-leftover hints, and persisted light/dark mode. The official
`v0.7.0` release is re-pointed to the final main commit so exactly one
official version contains the complete product.

## 0.8.0 — dashboard-first UI/UX mandate (spec §3–§10)

**What shipped (verified in this repository before merge):**
- **§3 Dashboard first view** — CPU, memory % + available RAM, GPU/VRAM (honest
  "Unavailable (no sensor)" fallback), system-drive free space, battery/AC,
  Auto Guardian state and last-refresh time render on the first panel. Findings,
  recommended actions and recent verified maintenance sit below; per-item detail
  is behind expanders. (Pester: dashboard token assertions in
  `tests/SystemGuardian.Tests/DesktopXaml.Tests.ps1`.)
- **§4 One Scan & Optimize** — `SmartReview_Click` now runs metrics + storage +
  temp + startup + memory + pending recovery + hardware diagnostics in one pass,
  classifies each finding into High/Medium/Low/Info from the measured value
  itself (free RAM %, CPU %, free GiB, logical bytes), groups them via
  `ListCollectionView`, and renders direct action buttons that only navigate or
  start read-only reviews. Summary text always distinguishes
  scanning/recommendations/approved/verified and ends with "nothing ran".
- **§5 Memory & storage & guardian UX** — memory evidence auto-presents when
  RAM ≥85% (once per episode, reset below 80%, read-only, never a leak claim);
  storage numbers always split estimated (content-verified) / logical (NTFS
  sizes) / actually-reclaimed (readback-confirmed cleanup records); guardian is
  one checkbox + one-step setup + Emergency stop, and background monitoring
  continues only through the scheduled windowless worker when the window is
  closed (stated in the UI).
- **§6 One-page storage overview** — new first sub-tab: drive totals/available
  from `DriveInfo`, largest categories from the last `DiskReport`, reclaimable
  candidates split across the three evidence classes, direct buttons into scan/
  preview/duplicates, and the standing "never by age or folder name" text.
- **§7 Auto Guardian simplified** — single on/off, "Set up safe monitoring…"
  one-confirmed-step (background agent + idle audit registration), combined
  status lines, local activity history moved into this tab, explicit
  automated-vs-needs-approval wording, no second poller when the window is
  closed.
- **§8 Self-optimization** — adaptive refresh (light native CPU/RAM tick every
  15 s, full sensor reload every 4th tick, timer stopped while minimized and
  restarted with a full refresh on restore), lazy first-open loads for the
  storage overview and guardian statuses, `VirtualizingPanel.VirtualizationMode=
  Recycling` on all long lists, capped history reads (≤10 records × ≤64 KiB),
  and measured actuals produced by CI (below). No premium-UI claim: visual
  quality is explicitly left to human review of the captured screenshots.
- **§9 Safety** — no new automatic actions; recovery engine, privilege broker
  and security policy code paths are untouched; Emergency stop still disables
  agent + audit + pending cleanups + temp policy in one step (regression
  asserted by the existing Pester safety suite and the EmergencyStop
  AutomationId wiring test).
- **§10 Evidence** — CI now (a) renders the running app off-screen via
  `--screenshot-dir` (6 PNGs: five sections + dark-theme dashboard, each
  asserted ≥10 KiB and uploaded as the `ui-screenshots` artifact), (b) runs
  `installer/measure-perf.ps1` emitting annotated baselines for UI-open-idle,
  UI-minimized, UI-closed, active scan (`guardian benchmark`) and scheduled
  maintenance (`guardian scheduled-audit`), and (c) keeps the in-app one-click
  diagnostic report (`Save diagnostic report...` writes a plain Markdown file —
  no Terminal required).

**Measured in CI for this PR** (GitHub Actions `windows-latest`, shared runner,
4 logical processors; annotations on the run + `perf-report.txt` in
`windows-build-logs`; PNGs in `ui-screenshots`):

| Scenario | Measured |
|---|---|
| Active scan path (`guardian benchmark`, 5 samples) | wall 2,512 ms · CPU 16 ms · avg machine CPU 0.16% · working set 28.6 MiB (peak 28.6 MiB) |
| UI open, idle (10 s sample) | CPU 0.00% of total machine capacity · working set 131.3 MiB |
| UI minimized (5 s sample) | CPU 0.00% · working set 131.6 MiB |
| UI closed | desktop process exits cleanly; monitoring lives only in the scheduled worker |
| Scheduled maintenance (`guardian scheduled-audit`) | wall 0.4 s · peak working set 28.6 MiB |
| Rendered screenshots | 6 PNGs captured and size-asserted (≥10 KiB each) → `ui-screenshots` artifact |

The prior ~252 MiB / 3.2% baseline is superseded by these runner numbers for
regression tracking; they are an order-of-magnitude baseline on shared
hardware, not a lab benchmark, and not the owner's laptop. UI-open idle CPU
sampled at 0.00% over 10 s (the adaptive light tick lands outside that
window); full-sensor reloads occur every fourth tick (≈60 s).

**Upgrade chain:** 0.6.1→current and 0.7.0→current in-place upgrades both
gated; `Directory.Build.props` FileVersion 0.8.0.0 is strictly newer than
0.6.2.0/0.7.0 baselines; ISS `MyAppVersion` bumped to 0.8.0 for the auto-published
`v0.8.0` release.

## Explicit non-claims
- No benchmark, timing or resource number is reported here that was not
  actually measured. CI durations above are measured; everything hardware-
  dependent is marked unverified.
- Builds are unsigned; checksums prove download integrity, not publisher
  identity.
- RAM cleaning, forced memory clearing, fabricated health scores and
  arbitrary process killing are not present by design.
