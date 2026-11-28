# ADR-0002: Safety, privilege, and rollback model

- **Status:** Accepted
- **Date:** 2026-11-28

## Context
A maintenance tool that can disable security controls or delete data is
dangerous. The product must be safe by construction, not by policy documents.

## Decision
1. A single `SafetyEngine` evaluates **every** mutating `OperationPlan` against a
   hard-coded deny-list and risk classification. No subsystem bypasses it.
2. The desktop app runs as a **standard user**. Privileged work goes to a separate
   **Privilege Broker** that only executes operations from a fixed allow-list,
   validated by a signed, timestamped, non-replayable request envelope.
3. Every destructive action produces a `RollbackRecord` (and, where supported, a
   System Restore point) **before** execution.
4. The audit log is **append-only and hash-chained** (SHA-256); tampering is
   detectable on read.
5. A global **Emergency Stop** halts all maintenance.

## Consequences
- Protected components (Defender, Firewall, WU, UAC, BitLocker, Secure Boot,
  recovery services, essential services) are mathematically unreachable by the
  operation catalog and the safety engine.
- Some aggressive “debloating” features are intentionally omitted.

## Alternatives considered
- Admin-by-default app: rejected — violates least privilege and the directive.
- Registry-cleaner heuristics: rejected — unsafe and low value.
