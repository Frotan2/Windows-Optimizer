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
