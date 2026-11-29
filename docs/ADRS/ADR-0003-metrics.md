# ADR-0003: Metric confidence taxonomy and no-fabrication rule

- **Status:** Accepted
- **Date:** 2026-11-28

## Context
The prototype presented `Win32_Processor.LoadPercentage` as CPU load without
qualification; that value is coarse and frequently reads 0, misleading users.
Many sensors (GPU temp, SMART, per-vendor telemetry) require license-restricted
SDKs.

## Decision
- Every metric is wrapped in `MetricSample` carrying a `MetricConfidence`:
  `Measured`, `Estimated`, `Unavailable`, `Unsupported`.
- The decision engine **discounts** `Estimated`/`Unavailable` evidence.
- The UI renders confidence distinctly (e.g., dimmed/“unsupported” for missing
  sensors).
- Vendor-specific readings are surfaced **only** through compliant adapters; when
  none exist, the value is `Unsupported` — never a guess.

## Consequences
- “Health scores” are not fabricated. The product shows what it can prove.
- Some dashboards will show fewer metrics on consumer hardware; this is honest.

## Alternatives considered
- Estimating GPU/thermal from models: rejected for default path — risks false
  readings; allowed only as explicitly labeled `Estimated` and opt-in.
