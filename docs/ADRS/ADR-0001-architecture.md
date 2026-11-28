# ADR-0001: Core architecture and technology stack

- **Status:** Accepted
- **Date:** 2026-11-28

## Context
The prototype was a single 200-line PowerShell script mixing UI, logic, and OS
calls with no safety gate, no rollback, and irreversible cleanup. The directive
requires a production-grade, measurable, safe Windows product.

## Decision
- **C# / .NET 8 LTS** as the primary stack (supported, long-lived, native Windows).
- **WinUI 3** for the desktop UI (Fluent Design, modern, packaged or unpackaged).
- Keep the **platform-independent core** free of Windows APIs so it is unit-tested
  on any OS; isolate Windows-specific code in `net8.0-windows` projects.
- Use **CIM/WMI (MI)**, Performance Counters, ETW, Task Scheduler, and System
  Restore from the platform layer; PowerShell only where it is the cleanest tool.
- **SQLite** (Microsoft.Data.Sqlite) for local history/config/rollback.
- A separately-installed **elevated privilege broker** for narrowly scoped ops.
- Dependency injection, structured logging, strongly typed contracts.

## Consequences
- Windows-only projects cannot compile on Linux CI; mitigated by cross-platform core
  tests + Windows CI matrix.
- Larger solution, but clear separation of concerns and auditable safety.

## Alternatives considered
- Pure PowerShell module: rejected — insufficient for a polished, performant UI and
  typed engine at the required scale.
- Electron/JS: rejected — violates the explicit native-Windows architecture
  preference and adds a heavy runtime.
