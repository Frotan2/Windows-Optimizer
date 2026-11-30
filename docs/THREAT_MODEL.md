# System Guardian — Threat Model & Safety Analysis

## Scope
System Guardian performs privileged system maintenance. Its attack surface is
local: a standard-user UI, an elevated privilege broker, scheduled tasks, and
local persistence (SQLite, JSONL audit log).

## Assets
- System integrity (OS, drivers, security controls).
- User data (documents, browser profiles, project files, credentials).
- Audit integrity (tamper evidence).
- User privacy (usage telemetry, locally stored only by default).

## Trust boundaries
1. **User ↔ UI** — all sensitive actions require explicit, per-operation approval.
2. **UI/Service (standard user) ↔ Privilege Broker (elevated)** — only over a
   named pipe with a signed, allow-listed, parameterized request envelope.
3. **Agent ↔ External AI (optional)** — isolated; can return *advice only*;
   cannot issue raw commands.
4. **Agent ↔ Local storage** — append-only hash-chained audit; SQLite with
   validated queries (parameterized, no string concatenation).

## Threats (STRIDE)
| Threat | Mitigation |
|---|---|
| **Spoofing** the broker request | Signed request envelope (HMAC/asymmetric), nonce + timestamp, replay protection. |
| **Tampering** with audit log | Hash chain; each record commits to the prior record's hash. |
| **Tampering** with files during cleanup | Reparse-point & symlink protection, strict path allow-lists, file-identity re-check immediately before delete, no glob deletion across directories. |
| **Repudiation** | Append-only audit with actor, action, before/after hashes, and approval id. |
| **Information disclosure** | Telemetry local-only by default; no outbound calls unless explicitly enabled; secrets never logged. |
| **Denial of service** | Performance budgets; agent self-throttles; Emergency Stop; never disables recovery services. |
| **Elevation of privilege** | Broker runs elevated but executes *only* allow-listed operations from a fixed catalog; no arbitrary command execution. |

## Non-negotiable deny-list (hard-coded)
The `SafetyEngine` and `PrivilegeBroker` refuse any operation that would:
- Disable or weaken Windows Defender / Microsoft Defender Antivirus / Real-time protection.
- Disable the Windows Firewall (all profiles).
- Disable or bypass Windows Update / delivery optimization of security updates.
- Lower UAC to "Never notify" / disable UAC.
- Disable/suspend BitLocker or Secure Boot.
- Disable recovery services (`WinRE`, `VSS`, `System Restore`), `Windows Error Reporting`.
- Remove drivers, runtimes, shared libraries, or dev dependencies merely because unused.
- Use indiscriminate registry cleaners, RAM-flushing hacks, mass service disabling, or unsupported kernel modifications.
- Delete personal files (Documents, Pictures, Downloads, Desktop, browser profiles, source projects, `.git`, credentials).

## Defects found in the v0.1 prototype
- `Win32_Processor.LoadPercentage` is coarse and often `0`; presented as CPU load without confidence tagging → fixed via confidence taxonomy.
- Temp cleanup matched only top-level `.tmp`/`.temp` and was irreversible → now preview-only, reparse-protected, with quarantine option.
- No rollback, no audit integrity, no risk classification, no dry-run.
- Weekly scheduled task ran with `RunLevel Limited` but the script itself never auto-deleted; still, there was no central safety gate.
- No separation of concerns; UI, logic, and OS calls were entangled in one file.

## Recovery
- Every destructive operation generates a `RollbackRecord` and (where supported)
  a System Restore point before execution.
- `RecoveryCenter` lists reversible actions and lets the user undo them.
- Emergency Stop halts all in-flight maintenance and disables the agent.

## Privilege broker: identity, IPC and request validation (implemented)

Scope: the elevated broker (`SystemGuardian.PrivilegeBroker.exe`), the named pipe
protocol, and the client (`BrokerClient` in the UI/CLI). The broker is the **only**
component that runs with administrator rights; the shared HMAC key proves message
integrity, never caller identity.

### What the broker verifies, in order

1. **Frame** — 4-byte length prefix capped at 64 KB, checked *before* allocation;
   malformed JSON rejected before any processing.
2. **Caller identity** (per connection, fail-closed) — the connecting process must
   be live, not the broker itself, in the broker's **logon session**, running as
   the **same user SID** (OpenProcess/OpenProcessToken/GetTokenInformation), and
   its image must live under the broker's own installation directory (sibling
   product binaries). Rejections log a detail; the client only ever sees the
   generic "Caller not authorized."
3. **Pipe DACL** — installing user + Administrators + LocalSystem only (no
   Everyone/Network).
4. **Signature** — HMAC over `{Plan, ApprovalId, Nonce, Timestamp, ValidateOnly}`
   so the validate-only bit cannot be flipped after signing.
5. **Timestamp** — ±5 minutes (past and future).
6. **Replay** — nonce tracked with **age-based expiry** (retention ≥ 2× skew;
   never a blind clear).
7. **Allow-list** — fixed catalog of six operations; anything else is rejected.
8. **Reversibility honesty** — the catalog is the authority; a client-declared
   value that disagrees is rejected (no false "automatic" claims).
9. **Parameter bounds** — length caps, control-character ban, pid parsing,
   `\Microsoft\` task-path guard, power-plan name allow-list, 16-parameter cap.
10. **Risk floor** — each operation has a minimum declared risk; callers may
    declare *higher* risk only, never lower (a client cannot talk the safety gate
    down).
11. **SafetyEngine re-evaluation** inside the broker (defense in depth).
12. **Serialized execution** — accept loop awaits the handler (no
    fire-and-forget race) and execution runs behind a `SemaphoreSlim`.

### Uninstall execution (no shell)

`UninstallApplication` parses the registry uninstall string explicitly (quoted
executable / `MsiExec.exe` pattern / rooted `.exe` only) and launches the real
binary — never `cmd.exe /c` — then verifies the uninstall entry is gone before
reporting success.

### Accepted residual risk

Same-user malware that can write into the installation directory can impersonate
the product binary and pass identity checks. It remains bounded by items 4-12:
six allow-listed operations, explicit parameters, no shell, hard deny-list.

### Test coverage

`tests/SystemGuardian.Windows.Tests/BrokerSecurityTests.cs`: tamper, flipped
validate-only, wrong key, expired timestamp, replay, allow-list, reversibility
honesty, risk floor, parameter bounds, malformed nonce, frame cap, identity
rejection (unit + live pipe), and a positive end-to-end execution of an
allow-listed HKCU change.
