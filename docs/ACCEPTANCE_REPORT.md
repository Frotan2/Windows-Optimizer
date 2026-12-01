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

## Explicit non-claims
- No benchmark, timing or resource number is reported here that was not
  actually measured. CI durations above are measured; everything hardware-
  dependent is marked unverified.
- Builds are unsigned; checksums prove download integrity, not publisher
  identity.
- RAM cleaning, forced memory clearing, fabricated health scores and
  arbitrary process killing are not present by design.
